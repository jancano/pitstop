import json
import os
import sys
import time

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
        send(id=request, result=dict(data=[dict(model="protocol-fixture")]))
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
        if prompt == "hold for approval":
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
