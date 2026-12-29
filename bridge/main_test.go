package main

import (
	"bytes"
	"encoding/json"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"
)

const chatID = "11111111-2222-3333-4444-555555555555"
const token = "33333333-2222-3333-4444-555555555555"

func TestInstallationRoots(t *testing.T) {
	base := t.TempDir()
	for _, name := range []string{"context-switch", "context-toggle"} {
		want := filepath.Join(base, name)
		exe := filepath.Join(want, "bin", "ContextSwitch.exe")
		if stateRoot(base, exe) != want {
			t.Fatal("wrong state folder", name)
		}
	}
}

func wire(v Obj) []byte {
	data, err := json.Marshal(v)
	if err != nil {
		panic(err)
	}
	return append(data, 10)
}

func clientLine(method, id string) []byte {
	return wire(Obj{"id": id, "method": method, "params": Obj{"threadId": chatID}})
}
func event(method string, p Obj) []byte {
	p["threadId"] = chatID
	return wire(Obj{"method": method, "params": p})
}

// The fake runtime answers only the adapter's private RPCs. Real client
// requests are recorded byte-for-byte so ordering and duplication are visible.
type fixture struct {
	b        *bridge
	s        *session
	events   chan []byte
	desktop  bytes.Buffer
	user     [][]byte
	internal []string
	hook     func(string, Obj) bool
}

func setup(t *testing.T) *fixture {
	t.Helper()
	home = t.TempDir()
	dir = home
	store(filepath.Join(home, "models_cache.json"), Obj{"models": []Obj{{"slug": "fixture", "context_window": 272000, "max_context_window": 872000, "effective_context_window_percent": 95}}})
	f := &fixture{events: make(chan []byte, 32)}
	f.b = newBridge(f, &f.desktop, nil, f.events)
	f.s = &session{id: chatID, instance: nonce(), seed: Obj{}, model: "fixture", actual: 258400, loaded: 258400, used: 14000, phase: "ready"}
	f.b.threads[chatID] = f.s
	f.put("on")
	return f
}
func (f *fixture) put(action string) {
	store(filepath.Join(dir, chatID+".request"), Obj{"instance": f.s.instance, "request": token, "action": action, "at": time.Now().Unix(), "model": f.s.model})
}
func (f *fixture) respond(v Obj, result Obj) { f.events <- wire(Obj{"id": v["id"], "result": result}) }
func (f *fixture) Write(line []byte) (int, error) {
	v := decode(line)
	if !strings.HasPrefix(str(v["id"]), f.b.prefix) {
		f.user = append(f.user, bytes.Clone(line))
		return len(line), nil
	}
	method := str(v["method"])
	f.internal = append(f.internal, method)
	if f.hook != nil && f.hook(method, v) {
		return len(line), nil
	}
	switch method {
	case "thread/queue/list":
		f.respond(v, Obj{"data": []Obj{}})
	case "thread/resume":
		f.respond(v, Obj{"thread": Obj{"id": chatID, "status": Obj{"type": "idle"}}, "model": "fixture", "approvalPolicy": "on-request", "sandbox": Obj{"type": "readOnly"}})
	case "thread/unsubscribe":
		f.respond(v, Obj{"status": "unsubscribed"})
	case "thread/settings/update":
		f.respond(v, Obj{})
	default:
		panic(method)
	}
	return len(line), nil
}
func TestDirectTurnKeepsFIFO(t *testing.T) {
	f := setup(t)
	a := clientLine("turn/start", "a")
	b := clientLine("turn/steer", "b")
	c := clientLine("turn/start", "c")
	d := clientLine("turn/interrupt", "d")
	f.hook = func(m string, v Obj) bool {
		if m == "thread/unsubscribe" {
			f.b.fromClient(b)
			f.b.fromClient(c)
			f.b.fromClient(d)
			if len(f.user) != 0 {
				t.Fatal("forwarded during private reload")
			}
			f.events <- event("thread/status/changed", Obj{"status": Obj{"type": "notLoaded"}})
			f.events <- event("thread/closed", Obj{})
			f.events <- event("thread/status/changed", Obj{"status": Obj{"type": "idle"}})
			f.events <- event("thread/tokenUsage/updated", Obj{"turnId": "history"})
		}
		return false
	}
	f.b.fromClient(a)
	if !reflect.DeepEqual(f.user, [][]byte{a, b, c, d}) || f.b.locked != "" || len(f.b.held) != 0 || f.desktop.Len() != 0 || f.s.phase != "awaiting_readback" {
		t.Fatalf("forwarded=%q desktop=%q phase=%s", f.user, f.desktop.String(), f.s.phase)
	}
}
func TestQueueWinsBeforeUnsubscribe(t *testing.T) {
	for _, mode := range []string{"notEmpty", "turnStarts", "queueChanged", "newSubmission", "cancel"} {
		t.Run(mode, func(t *testing.T) {
			f := setup(t)
			f.hook = func(m string, v Obj) bool {
				if m != "thread/queue/list" {
					return false
				}
				switch mode {
				case "notEmpty":
					f.respond(v, Obj{"data": []Obj{{"id": "native"}}})
					return true
				case "turnStarts":
					f.events <- event("turn/started", Obj{"turn": Obj{"id": "native"}})
				case "queueChanged":
					f.events <- event("thread/queue/changed", Obj{})
				case "newSubmission":
					f.b.fromClient(clientLine("thread/queue/add", "native"))
				case "cancel":
					f.put("cancel")
				}
				return false
			}
			f.b.apply(f.s, nil)
			if f.s.request != "" || strings.Contains(strings.Join(f.internal, " "), "unsubscribe") {
				t.Fatalf("consumed or detached while busy: %v", f.internal)
			}
			switch mode {
			case "turnStarts":
				if !f.s.busy() || !strings.Contains(f.desktop.String(), "turn/started") {
					t.Fatal("lost native turn")
				}
				f.b.fromServer(event("turn/completed", Obj{"turn": Obj{"status": "completed", "id": "native"}}))
			case "newSubmission":
				if len(f.user) != 1 || f.b.apply(f.s, nil) {
					t.Fatal("queue request lost or overtaken")
				}
				f.b.fromServer(wire(Obj{"id": "native", "result": Obj{"queuedSubmission": Obj{"id": "native"}}}))
			case "cancel":
				if f.b.apply(f.s, nil) {
					t.Fatal("cancelled request retried")
				}
				return
			}
			f.hook = nil
			f.b.apply(f.s, nil)
			if f.s.request != token || f.s.phase != "awaiting_readback" {
				t.Fatal("switch did not resume after idle")
			}
		})
	}
}
func TestOtherChatAndRealNotificationsPassThrough(t *testing.T) {
	f := setup(t)
	other := wire(Obj{"method": "turn/start", "id": "other", "params": Obj{"threadId": "another"}})
	queue := event("thread/queue/changed", Obj{})
	independent := wire(Obj{"method": "thread/closed", "params": Obj{"threadId": "another"}})
	f.hook = func(m string, v Obj) bool {
		if m == "thread/unsubscribe" {
			f.b.fromClient(other)
			f.events <- independent
			f.events <- queue
		}
		return false
	}
	f.b.apply(f.s, nil)
	if !reflect.DeepEqual(f.user, [][]byte{other}) || !bytes.Equal(f.desktop.Bytes(), append(independent, queue...)) {
		t.Fatal("unrelated traffic changed")
	}
}
func TestPreflightTimeoutReleasesInput(t *testing.T) {
	f := setup(t)
	f.hook = func(m string, v Obj) bool { return true }
	msg := clientLine("turn/start", "start")
	start := time.Now()
	f.b.fromClient(msg)
	if time.Since(start) > 2*time.Second || !reflect.DeepEqual(f.user, [][]byte{msg}) ||
		f.s.phase != "queue_unconfirmed" || len(f.internal) != 1 {
		t.Fatal("failed to release input on a stalled queue check")
	}
}
func TestRecoveryForwardsOnce(t *testing.T) {
	f := setup(t)
	broken := false
	f.hook = func(m string, v Obj) bool {
		if m == "thread/resume" && f.b.reloading && !broken {
			broken = true
			f.events <- wire(Obj{"id": v["id"], "error": Obj{"code": -1}})
			return true
		}
		return false
	}
	line := clientLine("turn/start", "a")
	f.b.fromClient(line)
	if f.s.phase != "restored" || !reflect.DeepEqual(f.user, [][]byte{line}) || f.s.loaded != 258400 {
		t.Fatal("restore or delivery failed")
	}
}
func TestLifecycle(t *testing.T) {
	f := setup(t)
	f.b.fromClient(clientLine("thread/queue/start", "1"))
	if !f.s.busy() || f.b.apply(f.s, nil) {
		t.Fatal("queue/start is active work")
	}
	f.b.fromServer(event("turn/started", Obj{"turn": Obj{"id": "turn1"}}))
	f.b.fromServer(event("turn/completed", Obj{"turn": Obj{"id": "stale", "status": "completed"}}))
	if !f.s.busy() {
		t.Fatal("outdated completion cleared current turn")
	}
	f.b.fromServer(event("turn/completed", Obj{"turn": Obj{"id": "turn1", "status": "completed"}}))
	f.b.fromServer(wire(Obj{"id": "1", "result": Obj{"turn": Obj{"id": "turn1", "status": "inProgress"}}}))
	if f.s.busy() {
		t.Fatal("late response resurrected turn")
	}
	f.b.fromServer(event("turn/started", Obj{"turn": Obj{"id": "turn2"}}))
	f.b.fromServer(event("turn/completed", Obj{"turn": Obj{"id": "turn2", "status": "interrupted"}}))
	if f.s.phase != "cancelled" || f.b.apply(f.s, nil) {
		t.Fatal("interrupted request retried")
	}
}

func TestModelChangeBypassesOldRequest(t *testing.T) {
	f := setup(t)
	line := wire(Obj{"id": "new-model", "method": "turn/start", "params": Obj{"threadId": chatID, "model": "other"}})
	f.b.fromClient(line)
	if !reflect.DeepEqual(f.user, [][]byte{line}) || len(f.internal) != 0 || f.s.used != 0 || f.s.actual != 0 {
		t.Fatal("used a pending budget for a new model")
	}
}

func TestIdleWithoutCompletion(t *testing.T) {
	f := setup(t)
	f.b.fromServer(event("turn/started", Obj{"turn": Obj{"id": "missing-end"}}))
	f.b.fromServer(event("thread/status/changed", Obj{"status": Obj{"type": "idle"}}))
	if !f.s.busy() || f.s.idleSince.IsZero() {
		t.Fatal("did not wait for completion")
	}
	// Shut the test loop down after its first successful end-to-end reload.
	stop := time.AfterFunc(3*time.Second, func() { close(f.events) })
	defer stop.Stop()
	f.hook = func(m string, v Obj) bool {
		if m == "thread/resume" && f.b.reloading && len(f.internal) == 6 {
			f.respond(v, Obj{"thread": Obj{"id": chatID, "status": Obj{"type": "idle"}}, "model": "fixture", "approvalPolicy": "on-request", "sandbox": Obj{"type": "readOnly"}})
			if stop.Stop() {
				close(f.events)
			}
			return true
		}
		return false
	}
	f.b.run()
	if f.s.phase != "awaiting_readback" || f.s.busy() || f.s.request != token {
		t.Fatalf("idle recovery failed: %v", f.internal)
	}
}
