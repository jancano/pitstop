"""Capture compiler and clangd evidence from the bundled module-semantics fixture."""

import argparse
import importlib.util
import json
import os
from pathlib import Path
from queue import Empty, Queue
import shutil
import subprocess
import sys
from threading import Thread
from time import monotonic, sleep


FIXTURE = Path(__file__).resolve().parents[1] / "tests" / "CppWorkspaces" / "module-semantics"


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


class Lsp:
    def __init__(self, process):
        self.process = process
        self.inbox = Queue()
        self.trace = []
        self.next_id = 0
        self.diagnostic_cache = {}
        Thread(target=self.receive, daemon=True).start()

    def receive(self):
        stream = self.process.stdout
        try:
            while line := stream.readline():
                headers = {}
                while line.strip():
                    key, value = line.decode("ascii").split(":", 1)
                    headers[key.lower()] = value.strip()
                    line = stream.readline()
                self.inbox.put(json.loads(stream.read(int(headers["content-length"]))))
        except Exception as error:
            self.inbox.put(error)

    def send(self, message):
        message = {"jsonrpc": "2.0", **message}
        self.trace.append({"send": message})
        content = json.dumps(message).encode("utf-8")
        self.process.stdin.write(f"Content-Length: {len(content)}\r\n\r\n".encode("ascii") + content)
        self.process.stdin.flush()

    def read(self, deadline):
        result = self.inbox.get(timeout=max(0, deadline - monotonic()))
        if isinstance(result, Exception):
            raise result
        self.trace.append({"receive": result})
        if result.get("method") == "textDocument/publishDiagnostics":
            params = result["params"]
            self.diagnostic_cache[(params["uri"], params.get("version"))] = params["diagnostics"]
        if "id" in result and "method" in result:
            self.send({"id": result["id"], "result": None})
        return result

    def notify(self, method, params):
        self.send({"method": method, "params": params})

    def request(self, method, params):
        self.next_id += 1
        request_id = self.next_id
        self.send({"id": request_id, "method": method, "params": params})
        deadline = monotonic() + 20
        try:
            while True:
                response = self.read(deadline)
                if response.get("id") == request_id and "method" not in response:
                    return response
        except Empty:
            self.notify("$/cancelRequest", {"id": request_id})
            return {"probeTimeout": True}

    def diagnostics(self, uri, version):
        deadline = monotonic() + 10
        try:
            while (uri, version) not in self.diagnostic_cache:
                self.read(deadline)
            return self.diagnostic_cache[(uri, version)]
        except Empty:
            return None


def position(text, token, offset=0):
    prefix = text[:text.index(token) + offset]
    return {"line": prefix.count("\n"), "character": len(prefix.rsplit("\n", 1)[-1])}


def run_lsp(workspace, clangd, report):
    commands = [row for row in json.loads((workspace / "compile_commands.json").read_text(encoding="utf-8"))
                if "--precompile" not in row["arguments"]]
    for row in commands:
        row["arguments"] = [argument for argument in row["arguments"] if not argument.startswith("-fmodule-file=")]
    database = workspace / "semantic"
    database.mkdir()
    write_json(database / "compile_commands.json", commands)
    with (report / "clangd.log").open("wb") as logs, subprocess.Popen(
            [str(clangd), "--experimental-modules-support", "--background-index", "--enable-config=false",
             f"--compile-commands-dir={database}", f"--query-driver={clangd.parent.as_posix()}/*"],
            cwd=workspace, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=logs) as process:
        lsp = Lsp(process)
        try:
            return collect_lsp(lsp, workspace)
        finally:
            if process.poll() is None:
                process.kill()
            process.wait(timeout=5)
            write_json(report / "lsp-trace.json", lsp.trace)


def collect_lsp(lsp, workspace):
    result = {"initialize": lsp.request("initialize", {
        "processId": os.getpid(), "rootUri": workspace.as_uri(), "capabilities": {
            "textDocument": {"documentSymbol": {"hierarchicalDocumentSymbolSupport": True},
                             "completion": {"completionItem": {"snippetSupport": True}}},
            "workspace": {"workspaceEdit": {"documentChanges": True}},
        }})}
    lsp.notify("initialized", {})
    docs = {}
    versions = {}

    def open_doc(file):
        text = (workspace / file).read_text(encoding="utf-8")
        docs[file] = {"uri": (workspace / file).as_uri()}
        versions[file] = 1
        lsp.notify("textDocument/didOpen", {"textDocument": {**docs[file], "languageId": "cpp", "version": 1, "text": text}})
        return text

    def change(file, text):
        versions[file] += 1
        lsp.notify("textDocument/didChange", {"textDocument": {**docs[file], "version": versions[file]},
                                              "contentChanges": [{"text": text}]})

    def ask(method, file, **params):
        return lsp.request(f"textDocument/{method}", {"textDocument": docs[file], **params})

    consumer = open_doc("consumer.cpp")
    result["consumerDiagnostics"] = lsp.diagnostics(docs["consumer.cpp"]["uri"], 1)
    evidence = open_doc("evidence.cppm")
    surface = open_doc("surface.cppm")
    internal = open_doc("internal.cppm")
    implementation = open_doc("total.cpp")
    result["documentSymbols"] = {file: ask("documentSymbol", file) for file in docs}
    result["workspaceSymbols"] = {query: lsp.request("workspace/symbol", {"query": query})
                                  for query in ("phase.evidence", "overload", "twice", "Record")}
    for method in ("declaration", "definition", "references", "rename", "symbolInfo"):
        extra = {"references": {"context": {"includeDeclaration": True}}, "rename": {"newName": "double_value"}}
        result[method] = ask(method, "consumer.cpp", position=position(consumer, "twice", 2), **extra.get(method, {}))
    result["importDefinition"] = ask("definition", "consumer.cpp", position=position(consumer, "phase.evidence", 8))
    result["exportedDeclarationReferences"] = ask("references", "evidence.cppm", position=position(evidence, "Record", 2),
                                                   context={"includeDeclaration": True})

    for label, imported in (("imported", True), ("unimported", False)):
        text = ("import phase.evidence;\n" if imported else "") + "int main() { return phase_api::twi; }\n"
        change("consumer.cpp", text)
        result[label + "Completion"] = ask("completion", "consumer.cpp", position=position(text, "twi", 3))
        diagnostics = lsp.diagnostics(docs["consumer.cpp"]["uri"], versions["consumer.cpp"])
        result[label + "Diagnostics"] = diagnostics
        start = position(text, "phase_api")
        end = position(text, "twi", 3)
        result[label + "CodeActions"] = ask("codeAction", "consumer.cpp", range={"start": start, "end": end},
                                            context={"diagnostics": diagnostics or []})

    def complete_buffer(file, text, token):
        change(file, text)
        return ask("completion", file, position=position(text, token, len(token)))

    result["unsavedScenarios"] = {}
    scenarios = result["unsavedScenarios"]
    changes = [
        ("exportedType", evidence.replace("int value;", "int value; int extra;"),
         "int probe() { return phase_api::Record{}.ext; }", "ext"),
        ("addedReexport", evidence.replace("export import :surface;", "export import :surface;\nexport import phase.standalone;"),
         "int probe() { return sizeof(Siz); }", "Siz"),
        ("removedExport", evidence.replace("constexpr int marker = 17;", ""),
         "int probe() { return mar; }", "mar"),
    ]
    for label, changed, body, token in changes:
        change("evidence.cppm", changed)
        scenarios[label] = complete_buffer("consumer.cpp", "import phase.evidence;\n" + body + "\n", token)
    change("evidence.cppm", evidence.replace("int read(Record);", "int read(Record, int);"))
    signature = "import phase.evidence;\nint probe() { return phase_api::read(phase_api::Record{}, ); }\n"
    change("consumer.cpp", signature)
    scenarios["changedSignature"] = ask("signatureHelp", "consumer.cpp", position=position(signature, "{}, ", 4))
    change("evidence.cppm", evidence)
    change("internal.cppm", internal + "\nnamespace phase_api { constexpr int detail_bonus() { return 9; } }\n")
    scenarios["internalPartition"] = complete_buffer("total.cpp", implementation.replace("detail_value()", "detail_bo"), "detail_bo")
    change("internal.cppm", internal)
    change("total.cpp", implementation)
    change("surface.cppm", surface + "\nexport namespace phase_api { int tripled(int); }\n")
    change("evidence.cppm", evidence + "\nexport int phase_probe_other();\n")
    scenarios["multipleRelatedBuffers"] = complete_buffer("consumer.cpp",
        "import phase.evidence;\nint probe() { return phase_api::tripl; }\n", "tripl")
    change("surface.cppm", surface)

    overlay = evidence + "\nexport int phase_probe_new();\n"
    change("evidence.cppm", overlay)
    result["unsavedProviderSymbols"] = ask("documentSymbol", "evidence.cppm")
    text = "import phase.evidence;\nint probe() { return phase_probe_ne; }\n"
    change("consumer.cpp", text)
    result["unsavedConsumerCompletion"] = ask("completion", "consumer.cpp", position=position(text, "phase_probe_ne", 14))
    (workspace / "evidence.cppm").write_text(overlay, encoding="utf-8")
    lsp.notify("textDocument/didSave", {"textDocument": docs["evidence.cppm"]})
    lsp.notify("workspace/didChangeWatchedFiles", {"changes": [{**docs["evidence.cppm"], "type": 2}]})
    change("consumer.cpp", text)
    result["savedConsumerCompletion"] = ask("completion", "consumer.cpp", position=position(text, "phase_probe_ne", 14))
    result["shutdown"] = lsp.request("shutdown", None)
    lsp.notify("exit", None)
    return result


def run_compiler(workspace, report, env):
    commands = json.loads((workspace / "compile_commands.json").read_text(encoding="utf-8"))
    attempts = {}
    for name in ("evidence.cppm", "surface.cppm", "internal.cppm", "read.cpp", "total.cpp", "consumer.cpp"):
        row = next(row for row in commands if row["file"] == name)
        args = iter(row["arguments"])
        command = []
        for arg in args:
            if arg == "-o":
                next(args)
            elif arg not in ("-c", "--precompile"):
                command.append(arg)
        for label, flags in (("ast.json", ["-fsyntax-only", "-Xclang", "-ast-dump=json"]),
                             ("ii", ["-E"]),
                             ("extract-api.json", ["-extract-api", "-o", "-"])):
            started = monotonic()
            completed = subprocess.run([*command, *flags], cwd=row["directory"], env=env,
                                       capture_output=True, timeout=30, check=False)
            key = f"{name}.{label}"
            (report / key).write_bytes(completed.stdout)
            (report / (key + ".stderr")).write_bytes(completed.stderr)
            attempts[key] = {"exitCode": completed.returncode, "seconds": monotonic() - started,
                             "bytes": len(completed.stdout)}
    write_json(report / "compiler.json", attempts)


def run_pitstop(workspace, report, pitstop, llvm, xmake, env):
    spec = importlib.util.spec_from_file_location("alpha_smoke", Path(__file__).with_name("alpha-package-smoke.py"))
    smoke = importlib.util.module_from_spec(spec)
    sys.dont_write_bytecode = True
    spec.loader.exec_module(smoke)
    state = report / "pitstop-state"
    state.mkdir()
    write_json(state / "trust.json", {"version": 1, "trusted": [str(workspace)]})
    suffix = ".exe" if os.name == "nt" else ""
    env = dict(env, PITSTOP_XMAKE=str(xmake), PITSTOP_LLVM_BIN=str(llvm / "bin"),
               PITSTOP_CLANGD=str(llvm / "bin" / f"clangd{suffix}"),
               PITSTOP_CLANG_SCAN_DEPS=str(llvm / "bin" / f"clang-scan-deps{suffix}"))
    tracked = {path: path.read_bytes() for path in workspace.iterdir() if path.is_file()}
    with (report / "pitstop-mcp.log").open("w", encoding="utf-8") as errors:
        client = smoke.Client(pitstop, workspace, state, errors, env)
        try:
            started = monotonic()
            client.send("initialize", {"protocolVersion": "2025-11-25", "capabilities": {},
                                       "clientInfo": {"name": "pitstop-module-semantic-probe", "version": "1"}})
            client.send("notifications/initialized", {}, request=False)
            while monotonic() < started + 120:
                api = client.call("module_semantics", name="phase.evidence", query="twice", limit=5)
                if api.get("symbols"):
                    break
                sleep(0.25)
            else:
                raise RuntimeError(f"Module source evidence did not arrive: {api}")
            if not any(item["qualifiedName"] == "phase_api::twice" and item["reexported"] for item in api["symbols"]):
                raise RuntimeError("The packaged server did not report the re-exported declaration")
            if len(api["implementations"]) != 2:
                raise RuntimeError("The packaged server did not confirm both implementation units")
            plan = client.call("module_rename_plan", name="phase.evidence", newName="phase.portable", limit=2)
            if plan.get("newName") != "phase.portable" or plan.get("fileCount", 0) < 6:
                raise RuntimeError(f"The packaged server did not prepare the expected rename: {plan}")
            write_json(report / "pitstop-mcp.json", {"seconds": monotonic() - started, "api": api, "rename": plan})
        finally:
            client.close()
    if any(path.read_bytes() != original for path, original in tracked.items()):
        raise RuntimeError("A read-only packaged verification tool wrote to a fixture input")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--llvm", type=Path, required=True)
    parser.add_argument("--xmake", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True, help="New directory for the isolated fixture and protocol evidence")
    parser.add_argument("--standard", choices=("23", "26"), default="23")
    parser.add_argument("--pitstop", type=Path, help="Also verify module semantics and rename preview over an actual MCP connection")
    args = parser.parse_args()
    llvm, xmake, output = (path.resolve() for path in (args.llvm, args.xmake, args.output))
    output.mkdir(parents=True)
    workspace = output / "fixture"
    shutil.copytree(FIXTURE, workspace)
    env = dict(os.environ, PATH=f"{llvm / 'bin'}{os.pathsep}{os.environ['PATH']}")
    suffix = ".exe" if os.name == "nt" else ""
    clangd = llvm / "bin" / f"clangd{suffix}"
    timings = {}
    steps = {
        "configure": ["f", "-m", "debug", "-p", "mingw", "--toolchain=llvm", f"--mingw={llvm}", f"--sdk={llvm}",
                      "--require=no", "-y", "--cxx26=" + ("y" if args.standard == "26" else "n")],
        "build": ["build", "-j", "2"],
        "run": ["run", "consumer"],
        "compileDatabase": ["project", "-k", "compile_commands", "--lsp=clangd", "."],
    }
    for step, command in steps.items():
        started = monotonic()
        with (output / f"{step}.log").open("wb") as logs:
            subprocess.run([str(xmake), *command], cwd=workspace, env=env, stdout=logs, stderr=subprocess.STDOUT,
                           timeout=180, check=True)
        timings[step] = monotonic() - started
    write_json(output / "timings.json", timings)
    run_compiler(workspace, output, env)
    if args.pitstop:
        run_pitstop(workspace, output, args.pitstop.resolve(), llvm, xmake, env)
    write_json(output / "lsp.json", run_lsp(workspace, clangd, output))


if __name__ == "__main__":
    main()
