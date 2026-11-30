#!/usr/bin/env python3
"""Record clangd actions and selection AST data without applying workspace edits."""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import subprocess
from time import perf_counter

spec = importlib.util.spec_from_file_location("semantic_probe", Path(__file__).with_name("module-semantic-probe.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)

SOURCE = """struct Point { int x; int y; };
struct Base { virtual void run(int) const = 0; };
struct Derived : Base { };
void declaration(int value);
static int internal(int input, int bias) { return input - bias; }
int example(int input) {
    int item = 11;
    int unused = 19;
    int value = input * 3 + 4;
    value += item;
    return internal(value, 6);
}
int constant_expression() {
    int value = 2 * 3 + 4;
    return value;
}
static int initial() {
    int seed = 7;
    return seed;
}
"""

INTERFACE = """export module rewrite.demo;

export int double_it(int value) {
    return value * 2;
}
"""


def probe_cross_file_fixes(clang_tidy, output):
    header = output / "settings.hpp"
    source = output / "settings.cpp"
    report = output / "clang-tidy-cross-file.yaml"
    header.write_text("struct Settings {\n    int width;\n    Settings();\n};\n", encoding="utf-8")
    source.write_text('#include "settings.hpp"\nSettings::Settings() : width(8) {}\n', encoding="utf-8")
    report.unlink(missing_ok=True)
    subprocess.run([str(clang_tidy), str(source), "--checks=-*,modernize-use-default-member-init",
                    "--header-filter=.*", f"--export-fixes={report}", "--", "-std=c++23"],
                   cwd=output, check=True, timeout=30)
    if report.is_file():
        print(f"Structured clang-tidy replacements: {report.name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--clangd", type=Path, required=True)
    parser.add_argument("--clang-tidy", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    clangd = args.clangd.resolve(strict=True)
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    path = output / "fixture.cpp"
    path.write_text(SOURCE, encoding="utf-8")
    uri = path.as_uri()
    results = {}
    with (output / "clangd.log").open("wb") as logs, subprocess.Popen(
            [str(clangd), "--enable-config=false", "--background-index=false"],
            cwd=output, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=logs) as process:
        lsp = module.Lsp(process)
        try:
            results["initialize"] = lsp.request("initialize", {
                "processId": os.getpid(), "rootUri": output.as_uri(),
                "capabilities": {
                    "textDocument": {"documentSymbol": {"hierarchicalDocumentSymbolSupport": True},
                        "codeAction": {"codeActionLiteralSupport": {"codeActionKind": {
                        "valueSet": ["quickfix", "refactor", "refactor.extract", "refactor.inline", "refactor.rewrite"]
                    }}}},
                    "workspace": {"applyEdit": True, "workspaceEdit": {"documentChanges": True}},
                },
                "initializationOptions": {"fallbackFlags": ["-std=c++23"]},
            })
            lsp.notify("initialized", {})
            lsp.notify("textDocument/didOpen", {"textDocument": {"uri": uri, "languageId": "cpp", "version": 1, "text": SOURCE}})
            results["diagnostics"] = lsp.diagnostics(uri, 1)
            results["outline"] = lsp.request("textDocument/documentSymbol", {"textDocument": {"uri": uri}})
            for name, token in {
                "extract-expression": "input * 3",
                "extract-constant-expression": "2 * 3",
                "inline-local": "static int initial() {\n    int seed = 7;\n    return seed;\n}",
                "extract-statements": "int value = input * 3 + 4;\n    value += item;",
                "extract-assignment": "value += item",
                "literal": "19", "variable": "item", "signature": "internal", "definition": "declaration",
                "record": "Point", "derived": "Derived", "body": "int example(int input) {\n    int item = 11;\n"
                "    int unused = 19;\n    int value = input * 3 + 4;\n    value += item;\n    return internal(value, 6);\n}",
            }.items():
                selection = {"start": module.position(SOURCE, token), "end": module.position(SOURCE, token, len(token))}
                request = {"textDocument": {"uri": uri}, "range": selection}
                start = perf_counter()
                actions = lsp.request("textDocument/codeAction", {**request, "context": {"diagnostics": []}})
                elapsed_actions = perf_counter() - start
                start = perf_counter()
                ast = lsp.request("textDocument/ast", request)
                answer = {"actions": actions, "ast": ast, "actionSeconds": elapsed_actions, "astSeconds": perf_counter() - start}
                for action in actions.get("result") or []:
                    command = action.get("command")
                    if isinstance(command, dict) and command.get("command") == "clangd.applyTweak":
                        before = len(lsp.trace)
                        response = lsp.request("workspace/executeCommand", command)
                        answer.setdefault("tweaks", []).append({
                            "command": command, "response": response,
                            "requests": [x["receive"] for x in lsp.trace[before:]
                                         if x.get("receive", {}).get("method") == "workspace/applyEdit"],
                        })
                results[name] = answer
            results["inlineReferences"] = lsp.request("textDocument/references", {"textDocument": {"uri": uri},
                "position": module.position(SOURCE, "seed"), "context": {"includeDeclaration": False}})
            module_path = output / "module.cppm"
            module_path.write_text(INTERFACE, encoding="utf-8")
            module_uri = module_path.as_uri()
            lsp.notify("textDocument/didOpen", {"textDocument": {"uri": module_uri, "languageId": "cpp", "version": 1, "text": INTERFACE}})
            results["moduleDiagnostics"] = lsp.diagnostics(module_uri, 1)
            results["moduleOutline"] = lsp.request("textDocument/documentSymbol", {"textDocument": {"uri": module_uri}})
            results["moduleFunction"] = lsp.request("textDocument/ast", {"textDocument": {"uri": module_uri},
                "range": {"start": module.position(INTERFACE, "int double_it"),
                          "end": module.position(INTERFACE, "}", 1)}})
            lsp.request("shutdown", None)
            lsp.notify("exit", None)
        finally:
            if process.poll() is None:
                process.kill()
            process.wait(timeout=5)
            module.write_json(output / "refactoring-evidence.json", results)
    for name, result in results.items():
        if "actions" in result:
            actions = result["actions"].get("result") or []
            print(f"{name}: {[action.get('title') for action in actions]} | {(result['ast'].get('result') or {}).get('kind')}")
    if args.clang_tidy:
        probe_cross_file_fixes(args.clang_tidy.resolve(strict=True), output)


if __name__ == "__main__":
    main()
