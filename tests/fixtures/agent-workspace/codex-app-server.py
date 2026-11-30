import json
import os
import sys
import time

if "--fixture-claude" in sys.argv:
    if "--version" in sys.argv:
        print("2.1.314 (Claude Code)")
        raise SystemExit(0)
    assert "--safe-mode" in sys.argv and "--strict-mcp-config" in sys.argv
    assert sys.argv[sys.argv.index("--tools") + 1] == ""
    assert sys.argv[sys.argv.index("--permission-mode") + 1] == "dontAsk"
    assert sys.argv[sys.argv.index("--disallowedTools") + 1] == "*"
    session = "483d74f1-2816-4716-82db-d74d3897acf5"
    resume = next((arg for arg in sys.argv if arg.startswith("--resume=")), None)
    if resume:
        assert resume == "--resume=" + session
    prompt = sys.stdin.read()
    if prompt == "interrupt Claude":
        time.sleep(30)
    model = sys.argv[sys.argv.index("--model") + 1] if "--model" in sys.argv else "default"
    effort = sys.argv[sys.argv.index("--effort") + 1] if "--effort" in sys.argv else "default"
    if "--json-schema" in sys.argv:
        assert "--no-session-persistence" in sys.argv and resume is None
        assert json.loads(sys.argv[sys.argv.index("--json-schema") + 1])["required"] == ["message"]
        assert not os.listdir(os.getcwd())
        payload = {} if "fixture invalid result" in prompt else {"message": f"Describe the selected change with {model}"}
        print(json.dumps(dict(structured_output=payload, is_error=False)))
        raise SystemExit(0)
    print(json.dumps(dict(result=f"{model}/{effort}: {prompt}", is_error=False, session_id=session)))
    raise SystemExit(0)

if "--version" in sys.argv:
    print("codex-cli 0.172.0 (protocol fixture)")
    raise SystemExit(0)

folder = os.getcwd()
thread = "test-thread-" + os.path.basename(folder)
number = 0
waiting = None


def send(**message):
    print(json.dumps(message), flush=True)


def event(method, **params):
    send(method=method, params=dict(threadId=thread, **params))


def complete(turn, text, state="completed"):
    item = "response-" + turn
    event("item/agentMessage/delta", turnId=turn, itemId=item, delta=text[:6])
    event("item/agentMessage/delta", turnId=turn, itemId=item, delta=text[6:])
    event("item/completed", turnId=turn, item=dict(id=item, type="agentMessage", text=text))
    event("turn/completed", turn=dict(id=turn, status=state))


for line in sys.stdin:
    message = json.loads(line)
    method = message.get("method")
    params = message.get("params", {})
    request = message.get("id")
    if method == "initialize":
        send(id=request, result=dict(userAgent="codex/test"))
    elif method == "account/read":
        account = None if "--fixture-signed-out" in sys.argv else dict(type="chatgpt")
        send(id=request, result=dict(account=account, requiresOpenaiAuth=True))
    elif method == "model/list":
        send(id=request, result=dict(data=[dict(model="protocol-fixture", isDefault=True, defaultReasoningEffort="low", supportedReasoningEfforts=[
            dict(reasoningEffort="low"), dict(reasoningEffort="high"), dict(reasoningEffort="max")])]))
    elif method in {"thread/start", "thread/resume"}:
        history = [] if method == "thread/start" else [dict(items=[dict(type="agentMessage", id="past", text="Resumed conversation")])]
        assert params["cwd"] == folder
        send(id=request, result=dict(cwd=folder, thread=dict(id=thread, cwd=folder, turns=history),
             sandbox=dict(type="readOnly" if params["sandbox"] == "read-only" else "workspaceWrite"),
             approvalPolicy=params["approvalPolicy"]))
    elif method == "turn/start":
        number += 1
        turn = "turn-" + str(number)
        prompt = params["input"][0]["text"]
        send(id=request, result=dict(turn=dict(id=turn, status="inProgress")))
        if prompt == "interrupt me":
            time.sleep(.15)
        event("turn/started", turn=dict(id=turn, status="inProgress"))
        if prompt == "report transport options":
            complete(turn, f'{params.get("model", "default")}/{params.get("effort", "default")}')
        elif prompt == "Review the return value in main.cpp.":
            complete(turn, "The change in [main.cpp](main.cpp#L2) makes the program exit with status **1**. "
                     "A caller that expects a successful exit will see this as a failure.\n\n"
                     "### Suggested change\n\nKeep the success return value if the program completed its work.\n\n"
                     "```cpp\nint main() {\n    return 0;\n}\n```\n\n"
                     "If status 1 is intentional, test it from the caller so the meaning is covered.")
        elif prompt == "hold for approval":
            waiting = turn
            send(id="approval-1", method="item/commandExecution/requestApproval", params=dict(threadId=thread, turnId=turn,
                 itemId="command-1", cwd=folder, command="test fixture command", reason="Deterministic protocol exercise"))
        elif prompt == "interrupt me":
            waiting = turn
            event("item/agentMessage/delta", turnId=turn, itemId="streamed-before-interrupt", delta="Fixture response is still streaming")
        elif prompt == "exercise transcript limits":
            for entry in range(430):
                event("item/completed", turnId=turn,
                      item=dict(id=f"command-{entry}", type="commandExecution", command="Fixture activity", status="completed", exitCode=0))
            for chunk in range(160):
                event("item/commandExecution/outputDelta", turnId=turn, itemId="large-output", delta="x" * 2048)
            complete(turn, "Fixture output complete")
        elif "outputSchema" in params:
            if "fixture defer result" in prompt:
                time.sleep(2)
            result = "malformed fixture result" if "fixture invalid result" in prompt else json.dumps(dict(message="Describe the selected change"))
            complete(turn, result)
        else:
            event("turn/plan/updated", plan=[dict(step="Read input", status="completed")])
            complete(turn, "Received " + prompt)
    elif method == "turn/interrupt":
        send(id=request, result={})
        complete(params["turnId"], "Interrupted", "interrupted")
    elif request == "approval-1" and waiting is not None:
        complete(waiting, "Decision " + message["result"]["decision"])
