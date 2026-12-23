"""Drives the check application through DevFlow with real Windows input and compares it with what the patches promise.

usage: drive.py <application> <patches applied, separated by commas, or "none">
"""
import json, os, subprocess, sys, time, urllib.error, urllib.request, uuid

APP, PATCHES = sys.argv[1], set(sys.argv[2].split(",")) - {"none"}
PORT = "9225"
LEASE = uuid.uuid4().hex  # the agent accepts changes only from the client that holds its lease
failures, rows = [], []


def post(path, body):
    request = urllib.request.Request("http://localhost:%s/api/v1/%s" % (PORT, path), json.dumps(body).encode(),
                                     {"Content-Type": "application/json", "X-DevFlow-Lease": LEASE})
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        raise RuntimeError("%s: %s %s" % (path, error.code, error.read().decode(errors="replace")))


def act(name, *args):
    answer = post("invoke/actions/check." + name, {"args": list(args)})
    if not answer.get("success", True) or answer.get("returnValue") is None:
        raise RuntimeError("check.%s: %s" % (name, answer))
    value = answer["returnValue"]
    return json.loads(value) if isinstance(value, str) else value


def pointer(kind, point):
    if not act(kind, point["x"], point["y"])["sent"]:
        raise RuntimeError("Windows refused the mouse input: " + kind)
    time.sleep(0.15)


def send_text(text):
    if not act("type", text)["sent"]:
        raise RuntimeError("Windows refused the keyboard input")


def click(point):
    pointer("press", point)
    pointer("release", point)


def wait(condition, what):
    end = time.time() + 10
    while time.time() < end:
        state = act("state")
        if condition(state):
            time.sleep(0.3)
            return act("state")
        time.sleep(0.1)
    raise RuntimeError("timeout waiting until %s: %s" % (what, state))


def expect(name, ok, seen):
    rows.append("| %s | %s | %s |" % (name, "as expected" if ok else "**NOT as expected**", seen))
    if not ok:
        failures.append(name)


def reset():
    act("reset")
    wait(lambda s: s["foreground"] and s["focused"] and s["visibleLines"] > 10, "the editor has the focus")
    return act("mark")


def typing():
    before = reset()
    send_text("x")
    after = wait(lambda s: s["textLength"] == before["textLength"] + 1, "the character is typed")
    built, visible = after["builtLines"], after["visibleLines"]
    if "folding-redraw" in PATCHES:
        expect("typing in nested open sections builds only the changed line", built == 1, "%d of %d lines" % (built, visible))
    else:
        expect("without the patch it builds every visible line", built >= visible, "%d of %d lines" % (built, visible))
    if "folding-markers" in PATCHES:
        expect("typing keeps the folding markers", after["newMarkers"] == 0 and after["markers"] > 3,
               "%d of %d markers new" % (after["newMarkers"], after["markers"]))
    else:
        expect("without the patch typing recreates the markers", after["newMarkers"] == after["markers"] > 3,
               "%d of %d markers new" % (after["newMarkers"], after["markers"]))


def scrolling():
    reset()
    after = act("scroll-lines", 6)
    if "folding-markers" in PATCHES:
        expect("scrolling creates markers only for sections that come into view", after["newMarkers"] < after["markers"] / 2,
               "%d of %d markers new" % (after["newMarkers"], after["markers"]))
    else:
        expect("without the patch scrolling recreates the markers", after["newMarkers"] == after["markers"],
               "%d of %d markers new" % (after["newMarkers"], after["markers"]))


def folding():
    before = reset()
    index = 3
    click(act("marker-point", index))
    folded = wait(lambda s: s["foldedSections"] == 1, "the section is folded")
    length = folded["textLength"]
    send_text("y")
    typed = wait(lambda s: s["textLength"] == length + 1, "a character is typed beside the folded section")
    click(act("marker-point", index))
    opened = wait(lambda s: s["foldedSections"] == 0, "the section is open again")
    expect("a click on a marker folds and opens its section, also after typing",
           typed["foldedSections"] == 1 and opened["markers"] == before["markers"],
           "%d markers before, %d after" % (before["markers"], opened["markers"]))


def drag():
    """Presses in line 5 and drags to line 7. The caller releases the button."""
    pointer("press", act("point", 5, 3))
    pointer("move", act("point", 6, 6))
    pointer("move", act("point", 7, 10))
    return wait(lambda s: s["mode"] == "Normal" and s["selectionLength"] > 0, "the drag selects text")


def selection_normal():
    reset()
    selected = drag()
    pointer("release", act("point", 7, 10))
    wait(lambda s: s["leftButton"] == "Released", "the button is up")
    pointer("move", act("point", 12, 15))
    after = act("state")
    expect("a normal drag selects, and moving afterwards changes nothing",
           after["mode"] == "None" and after["selectionLength"] == selected["selectionLength"] > 0,
           "%d characters, then %d" % (selected["selectionLength"], after["selectionLength"]))


def selection_release_handled_by_parent():
    reset()
    selected = drag()
    act("swallow-next-button-up")
    pointer("release", act("point", 7, 10))
    wait(lambda s: s["leftButton"] == "Released" and s["swallowedButtonUps"] == 1, "the window handled the release")
    pointer("move", act("point", 12, 15))
    after = act("state")
    seen = "%d characters, then %d; mode %s" % (selected["selectionLength"], after["selectionLength"], after["mode"])
    if "selection-button" in PATCHES:
        expect("moving without the button leaves the selection alone when a parent handled the release",
               after["mode"] == "None" and after["selectionLength"] == selected["selectionLength"], seen)
    else:
        expect("without the patch the selection follows the bare mouse when a parent handled the release",
               after["mode"] == "Normal" and after["selectionLength"] > selected["selectionLength"], seen)


def selection_dialog():
    """Only reported: does a dialog that opens during a drag leave the selection running?"""
    reset()
    selected = drag()
    act("open-dialog")
    wait(lambda s: s["dialogOpen"], "the dialog is open")
    pointer("release", act("point", 7, 10))
    act("close-dialog")
    wait(lambda s: not s["dialogOpen"] and s["leftButton"] == "Released", "the dialog is closed")
    pointer("move", act("point", 12, 15))
    after = act("state")
    rows.append("| a dialog opens during the drag | reported only | %d characters, then %d; mode %s |"
                % (selected["selectionLength"], after["selectionLength"], after["mode"]))


process = subprocess.Popen([APP], env=dict(os.environ, DEVFLOW_AGENT_PORT=PORT))
try:
    for _ in range(60):
        try:
            urllib.request.urlopen("http://localhost:%s/api/v1/agent/status" % PORT, timeout=2).close()
            break
        except OSError:
            if process.poll() is not None:
                sys.exit("the application ended with %s" % process.returncode)
            time.sleep(0.5)
    else:
        sys.exit("no DevFlow agent on port " + PORT)
    lease = post("agent/lease", {"action": "claim", "leaseId": LEASE, "holderKind": "integration-test",
                                 "label": "Windows check", "force": True})
    if not lease.get("allowed"):
        sys.exit("the DevFlow lease was not granted: %s" % lease)
    for check in (typing, scrolling, folding, selection_normal, selection_release_handled_by_parent, selection_dialog):
        try:
            check()
        except Exception as error:  # one broken check must not hide the others
            expect(check.__name__, False, str(error).replace("|", "/")[:600])
            try:
                pointer("release", act("point", 7, 10))
                act("close-dialog")
            except Exception:
                pass
finally:
    process.kill()
    process.wait()

report = "\n".join(["### Patches: " + (", ".join(sorted(PATCHES)) or "none"), "", "| Check | Result | Seen |", "|---|---|---|"] + rows)
print(report)
if os.environ.get("GITHUB_STEP_SUMMARY"):
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
        summary.write(report + "\n")
sys.exit(1 if failures else 0)
