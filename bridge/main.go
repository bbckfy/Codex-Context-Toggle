// Windows-only, local stdio adapter. No HTTP listener, chat logs or tool execution.
// Idle unsubscribe/resume pattern inspired by Fandy-ust/codex-context-control (MIT).
package main

import (
	"bufio"
	"bytes"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strings"
	"syscall"
	"time"
	"unsafe"
)

type Obj = map[string]any

func obj(v any) Obj    { x, _ := v.(Obj); return x }
func str(v any) string { x, _ := v.(string); return x }
func number(v any) int { x, _ := v.(float64); return int(x) }
func selectKeys(from Obj, names string) Obj {
	out := Obj{}
	for _, k := range strings.Fields(names) {
		if v, ok := from[k]; ok {
			out[k] = v
		}
	}
	return out
}
func merge(to, from Obj) {
	for k, v := range from {
		to[k] = v
	}
}
func nonce() string {
	var data [16]byte
	if _, e := rand.Read(data[:]); e != nil {
		panic(e)
	}
	return hex.EncodeToString(data[:])
}

var valid = regexp.MustCompile("^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$")
var home, dir string

func read(path string) Obj {
	b, e := os.ReadFile(path)
	if e != nil {
		return nil
	}
	var o Obj
	json.Unmarshal(b, &o)
	return o
}
func store(path string, o Obj) {
	data, e := json.Marshal(o)
	if e != nil {
		return
	}
	tmp, e := os.CreateTemp(dir, ".state-")
	if e != nil {
		return
	}
	defer os.Remove(tmp.Name())
	_, e = tmp.Write(data)
	if tmp.Close() != nil || e != nil {
		return
	}
	// A reader on Windows can briefly hold a handle without delete sharing.
	for i := 0; i < 3; i++ {
		if os.Rename(tmp.Name(), path) == nil {
			return
		}
		if i < 2 {
			time.Sleep(5 * time.Millisecond)
		}
	}
}

// Resolve the current Store package on every desktop launch, including after
// updates. For direct invocation use the installer record beside this binary.
var desktopParent bool

func digest(file string) ([]byte, error) {
	f, err := os.Open(file)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	hash := sha256.New()
	if _, err = io.Copy(hash, f); err != nil {
		return nil, err
	}
	return hash.Sum(nil), nil
}
func updatedRuntime(pkg string) string {
	target, err := os.Stat(pkg)
	if err != nil {
		return ""
	}
	wanted, err := digest(pkg)
	if err != nil {
		return ""
	}
	root := filepath.Join(os.Getenv("LOCALAPPDATA"), "OpenAI", "Codex", "bin")
	entries, err := os.ReadDir(root)
	if err != nil {
		return ""
	}
	for _, entry := range entries {
		if !entry.IsDir() {
			continue
		}
		name := filepath.Join(root, entry.Name(), "codex.exe")
		if f, err := os.Stat(name); err == nil && f.Size() == target.Size() {
			actual, err := digest(name)
			if err == nil && bytes.Equal(actual, wanted) {
				return name
			}
		}
	}
	return ""
}
func binary() string {
	self, err := os.Executable()
	if err != nil {
		return ""
	}
	folder := filepath.Dir(self)
	installed, _ := os.ReadFile(filepath.Join(folder, "package.txt"))
	installedPackage := strings.TrimSpace(string(installed))
	record, _ := os.ReadFile(filepath.Join(folder, "runtime.txt"))
	pin := strings.TrimSpace(string(record))
	if !filepath.IsAbs(pin) || !strings.EqualFold(filepath.Base(pin), "codex.exe") || strings.EqualFold(pin, self) {
		return ""
	}
	h, err := syscall.OpenProcess(0x1000, false, uint32(os.Getppid()))
	if err == nil {
		defer syscall.CloseHandle(h)
		buf := make([]uint16, 32768)
		n := uint32(len(buf))
		f := syscall.NewLazyDLL("kernel32.dll").NewProc("QueryFullProcessImageNameW")
		ok, _, _ := f.Call(uintptr(h), 0, uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&n)))
		if ok != 0 {
			parent := syscall.UTF16ToString(buf)
			base := strings.ToLower(filepath.Base(parent))
			pkg := strings.ToLower(filepath.Base(filepath.Dir(filepath.Dir(parent))))
			if (base == "chatgpt.exe" || base == "codex.exe") && strings.HasPrefix(pkg, "openai.codex_") && strings.HasSuffix(pkg, "__2p2nqsd0c76g0") &&
				strings.Contains(strings.ToLower(parent), "\\windowsapps\\") {
				desktopParent = true
				exe := filepath.Join(filepath.Dir(parent), "resources", "codex.exe")
				if !strings.EqualFold(exe, installedPackage) {
					return updatedRuntime(exe)
				}
				if _, err := os.Stat(pin); err != nil {
					return updatedRuntime(exe)
				}
			}
		}
	}
	return pin
}

// Pre-release local installations use the same executable names under
// CODEX_HOME/context-switch/bin. Keep their live state and preferences there.
func stateRoot(base, executable string) string {
	legacy := filepath.Join(base, "context-switch")
	if strings.EqualFold(filepath.Dir(executable), filepath.Join(legacy, "bin")) {
		return legacy
	}
	return filepath.Join(base, "context-toggle")
}
func main() {
	home = os.Getenv("CODEX_HOME")
	if home == "" {
		user, _ := os.UserHomeDir()
		home = filepath.Join(user, ".codex")
	}
	self, _ := os.Executable()
	dir = filepath.Join(stateRoot(home, self), "live")
	args := os.Args[1:]
	stdio := false
	for i, a := range args {
		if a == "app-server" && (i+1 == len(args) || strings.HasPrefix(args[i+1], "-")) {
			stdio = true
		}
		if a == "--listen" && i+1 < len(args) && args[i+1] != "stdio://" || strings.HasPrefix(a, "--listen=") && a != "--listen=stdio://" {
			stdio = false
			break
		}
	}
	exe := binary()
	if exe == "" {
		fmt.Fprintln(os.Stderr, "Codex Desktop runtime not found. Reopen Setup to repair the installation.")
		os.Exit(1)
	}
	child := exec.Command(exe, args...)
	child.Stderr = os.Stderr
	if stdio || strings.Contains(" "+strings.Join(args, " ")+" ", " exec-server ") {
		child.SysProcAttr = &syscall.SysProcAttr{CreationFlags: 0x08000000}
	}
	for _, v := range os.Environ() {
		if strings.HasPrefix(strings.ToUpper(v), "PATH=") {
			v += ";" + filepath.Dir(exe)
		}
		if strings.HasPrefix(strings.ToUpper(v), "CODEX_APP_RUNTIME_CLI_PATH=") {
			v = "CODEX_APP_RUNTIME_CLI_PATH=" + exe
		}
		if !strings.HasPrefix(strings.ToUpper(v), "CODEX_CLI_PATH=") {
			child.Env = append(child.Env, v)
		}
	}
	if !stdio || os.MkdirAll(dir, 0700) != nil {
		child.Stdin = os.Stdin
		child.Stdout = os.Stdout
		if e := child.Run(); e != nil {
			if child.ProcessState != nil {
				os.Exit(child.ProcessState.ExitCode())
			}
			fmt.Fprintln(os.Stderr, e)
			os.Exit(1)
		}
		return
	}
	input, e := child.StdinPipe()
	if e != nil {
		os.Exit(1)
	}
	output, e := child.StdoutPipe()
	if e != nil {
		os.Exit(1)
	}
	if e = child.Start(); e != nil {
		fmt.Fprintln(os.Stderr, e)
		os.Exit(1)
	}
	if desktopParent {
		self, err := os.Executable()
		if err == nil {
			folder := filepath.Dir(self)
			panel := exec.Command(filepath.Join(folder, "ContextToggle.exe"), "--desktop")
			panel.Dir = folder
			if panel.Start() == nil {
				panel.Process.Release()
			}
		}
	}
	b := newBridge(input, os.Stdout, lines(os.Stdin), lines(output))
	b.run()
	input.Close()
	go func() { time.Sleep(6 * time.Second); child.Process.Kill() }()
	for line := range b.server {
		if !bytes.Contains(line, []byte(b.prefix)) {
			os.Stdout.Write(line)
		}
	}
	child.Wait()
	os.Exit(child.ProcessState.ExitCode())
}
func lines(r io.Reader) <-chan []byte {
	c := make(chan []byte, 8)
	go func() {
		defer close(c)
		in := bufio.NewReaderSize(r, 65536)
		for {
			line, err := in.ReadBytes(10)
			if len(line) > 0 {
				c <- line
			}
			if err != nil {
				return
			}
		}
	}()
	return c
}

type session struct {
	id, instance, model, phase, request string
	seed, settings                      Obj
	used, actual, expected, loaded      int
	turn                                string
	lastDone                            string
	starting, queueCalls                int
	active, queued                      bool
	epoch                               uint64
	after, idleSince                    time.Time
	normal, extended                    int
	lastFocus                           int64
}

// This is the entire on-disk state shared with the widget. Never serialize
// the RPC seed, provider configuration, instructions or message contents.
func (s *session) busy() bool { return s.starting > 0 || s.active || s.turn != "" }

func (s *session) save() {
	store(filepath.Join(dir, s.id+".json"), Obj{
		"instance": s.instance,
		"pid":      os.Getpid(), "model": s.model, "phase": s.phase, "request": s.request,
		"used": s.used, "observed": s.actual, "loaded": s.loaded, "expected": s.expected,
		"at":         time.Now().Unix(),
		"idleSwitch": true, "running": s.busy(), "queueBusy": s.queued || s.queueCalls > 0,
		"adapterVersion": "2.2.1",
		"normal":         s.normal, "extended": s.extended, "focused": s.lastFocus})
}
func (s *session) setModel(model string) {
	if model == "" {
		return
	}
	if model != s.model {
		s.model = model
		s.actual = 0
		s.loaded = 0
		s.used = 0
		s.expected = 0
		s.phase = "ready"
		s.normal = 0
		s.extended = 0
	}
	if s.normal == 0 {
		_, s.normal = s.limits("off")
		_, s.extended = s.limits("on")
	}
}
func (b *bridge) drop(id string) {
	if s := b.threads[id]; s != nil {
		s.phaseIs("detached")
		delete(b.threads, id)
	}
}
func (s *session) phaseIs(v string) { s.phase = v; s.save() }

type bridge struct {
	input, output    io.Writer
	client, server   <-chan []byte
	threads          map[string]*session
	calls            map[string]Obj
	starts, queues   map[string]*session
	prefix, locked   string
	held             [][]byte
	reloading, yield bool
	deadline         time.Time
	seq              int
	dead             bool
}

func newBridge(in, out io.Writer, client, server <-chan []byte) *bridge {
	return &bridge{input: in, output: out, client: client, server: server, threads: map[string]*session{},
		calls: map[string]Obj{}, starts: map[string]*session{}, queues: map[string]*session{}, prefix: "context-switch-" + nonce() + "-"}
}

func decode(line []byte) Obj { var o Obj; json.Unmarshal(line, &o); return o }
func (b *bridge) run() {
	tick := time.NewTicker(120 * time.Millisecond)
	defer tick.Stop()
	var last, retry time.Time
	for !b.dead {
		select {
		case now := <-tick.C:
			// An atomic replacement need not advance the directory timestamp
			// on all Windows filesystems. Also check on a bounded fallback.
			info, err := os.Stat(dir)
			if err != nil || last.Equal(info.ModTime()) && now.Before(retry) {
				continue
			}
			last, retry = info.ModTime(), now.Add(750*time.Millisecond)
			for _, s := range b.threads {
				if b.dead {
					return
				}
				if s.busy() && s.idleSince.IsZero() || s.queueCalls > 0 {
					continue
				}
				if !s.idleSince.IsZero() {
					// Idle can precede turn/completed. Recover if the final
					// notification was omitted, never during a pending start.
					if now.Sub(s.idleSince) < 600*time.Millisecond || s.starting > 0 {
						retry = now
						continue
					}
					s.turn, s.active, s.idleSince = "", false, time.Time{}
					s.save()
				}
				if now.Before(s.after) {
					retry = minTime(retry, s.after)
					continue
				}
				b.apply(s, nil)
				if !s.after.IsZero() && s.after.After(now) {
					retry = minTime(retry, s.after)
				}
			}
		case line, ok := <-b.client:
			if !ok {
				return
			}
			b.fromClient(line)
		case line, ok := <-b.server:
			if !ok {
				return
			}
			b.fromServer(line)
		}
	}
}

func minTime(a, b time.Time) time.Time {
	if a.Before(b) {
		return a
	}
	return b
}

const fields = "config baseInstructions developerInstructions useSearchMcp personality"

func (b *bridge) fromClient(line []byte) {
	v := decode(line)
	m := str(v["method"])
	p := obj(v["params"])
	id := str(p["threadId"])
	otherModel := false
	if s := b.threads[id]; s != nil {
		model := str(p["model"])
		otherModel = model != "" && model != s.model
	}
	if b.locked != "" && id == b.locked && m != "" {
		// The initiating line is already at the front. Never recurse into
		// apply while draining, including for a second turn/start.
		b.held = append(b.held, line)
		if otherModel || m != "turn/start" && m != "turn/steer" {
			b.yield = true
		}
		return
	}
	if m == "turn/start" && b.locked == "" && !otherModel {
		if s := b.threads[id]; s != nil && !s.busy() && s.queueCalls == 0 && b.apply(s, line) {
			return
		}
	}
	b.forward(line, v)
}

func (b *bridge) forward(line []byte, v Obj) {
	m := str(v["method"])
	p := obj(v["params"])
	id := str(p["threadId"])
	key := fmt.Sprint(v["id"])
	if m == "thread/start" || m == "thread/resume" || m == "thread/fork" {
		b.calls[key] = selectKeys(p, fields)
	}
	if m == "thread/unsubscribe" || m == "thread/archive" || m == "thread/delete" {
		b.drop(id)
	}
	if s := b.threads[id]; s != nil {
		if m == "turn/start" || m == "thread/queue/start" {
			s.setModel(str(p["model"]))
			s.lastFocus = time.Now().UnixMilli()
			s.starting++
			s.epoch++
			s.idleSince = time.Time{}
			b.starts[key] = s
			s.save()
		} else if strings.HasPrefix(m, "thread/queue/") && m != "thread/queue/list" {
			s.queueCalls++
			s.epoch++
			b.queues[key] = s
		}
	}
	if _, err := b.input.Write(line); err != nil {
		b.dead = true
	}
}

func (b *bridge) reply(v Obj) {
	k := fmt.Sprint(v["id"])
	r := obj(v["result"])
	if s, ok := b.queues[k]; ok {
		delete(b.queues, k)
		s.queueCalls--
		if b.threads[s.id] == s {
			if r["queuedSubmission"] != nil {
				s.queued = true
			}
			s.after = time.Now().Add(150 * time.Millisecond)
			s.save()
		}
	}
	if s, ok := b.starts[k]; ok {
		delete(b.starts, k)
		s.starting--
		if b.threads[s.id] == s {
			turn := obj(r["turn"])
			if str(turn["status"]) == "inProgress" && str(turn["id"]) != s.lastDone &&
				s.turn == "" && s.idleSince.IsZero() {
				s.turn = str(turn["id"])
			}
			s.save()
		}
	}
	seed, ok := b.calls[k]
	if !ok {
		return
	}
	delete(b.calls, k)
	t := obj(r["thread"])
	id := str(t["id"])
	if !valid.MatchString(id) || t["ephemeral"] == true || t["canAcceptDirectInput"] == false || str(t["parentThreadId"]) != "" {
		return
	}
	s := b.threads[id]
	if s == nil {
		s = &session{id: id, instance: nonce(), phase: "ready", seed: Obj{}}
		b.threads[id] = s
	}
	merge(s.seed, seed)
	s.setModel(str(r["model"]))
	if obj(t["status"])["type"] == "active" {
		s.active = true
		s.idleSince = time.Time{}
	}
	s.lastFocus = time.Now().UnixMilli()
	s.save()
}

func (b *bridge) fromServer(line []byte) {
	if !bytes.Contains(line, []byte(b.prefix)) && !bytes.Contains(line, []byte("thread/")) && !bytes.Contains(line, []byte("turn/")) && len(b.calls) == 0 && len(b.starts) == 0 && len(b.queues) == 0 {
		if _, e := b.output.Write(line); e != nil {
			b.dead = true
		}
		return
	}
	v := decode(line)
	m := str(v["method"])
	if m == "" && strings.HasPrefix(str(v["id"]), b.prefix) {
		return
	}
	p := obj(v["params"])
	id := str(p["threadId"])
	if m == "thread/started" {
		id = str(obj(p["thread"])["id"])
	}
	s := b.threads[id]
	// A private unsubscribe/resume emits transient notLoaded, idle and
	// historical usage. Never tell the desktop its live chat disappeared.
	// All genuine turns, queue changes, errors and other chats pass through.
	if s != nil && id == b.locked && b.reloading && !s.busy() {
		switch m {
		case "thread/closed", "thread/started", "thread/tokenUsage/updated":
			return
		case "thread/status/changed":
			status := str(obj(p["status"])["type"])
			if status == "notLoaded" || status == "idle" {
				return
			}
		}
	}
	if _, e := b.output.Write(line); e != nil {
		b.dead = true
		return
	}
	if m == "" && v["id"] != nil {
		b.reply(v)
		return
	}
	if s == nil {
		return
	}
	switch m {
	case "thread/settings/updated":
		if b.reloading && b.locked == id {
			return
		}
		ts := obj(p["threadSettings"])
		s.settings = selectKeys(ts, "summary environments")
		s.setModel(str(ts["model"]))
		s.save()
	case "thread/queue/changed":
		s.epoch++
		s.queued = true
		s.after = time.Now().Add(150 * time.Millisecond)
		s.save()
	case "thread/status/changed":
		switch str(obj(p["status"])["type"]) {
		case "active":
			s.epoch++
			s.active = true
			s.idleSince = time.Time{}
			s.save()
		case "idle":
			if s.busy() {
				s.idleSince = time.Now()
				s.after = s.idleSince.Add(150 * time.Millisecond)
			}
		}
	case "turn/started":
		s.epoch++
		s.queued = false
		s.active = true
		s.turn = str(obj(p["turn"])["id"])
		s.idleSince = time.Time{}
		s.lastFocus = time.Now().UnixMilli()
		s.save()
	case "thread/tokenUsage/updated":
		// Historical usage protects against shrinking without confirming a new window.
		u := obj(p["tokenUsage"])
		usage := number(obj(u["last"])["totalTokens"])
		if s.turn == "" && s.actual == 0 && s.phase == "ready" && usage > 0 {
			s.used = usage
			s.save()
		}
		if s.turn == "" || s.turn != str(p["turnId"]) {
			return
		}
		w := number(u["modelContextWindow"])
		if w > 0 && usage > 0 {
			s.actual = w
			s.loaded = w
			s.used = usage
			if s.phase == "awaiting_readback" || s.phase == "verified" || s.phase == "window_mismatch" {
				if w == s.expected {
					s.phase = "verified"
				} else {
					s.phase = "window_mismatch"
				}
			}
			s.save()
		}
	case "turn/completed":
		turn := obj(p["turn"])
		if done := str(turn["id"]); done != "" && s.turn != "" && s.turn != done {
			return
		}
		s.epoch++
		s.lastDone = str(turn["id"])
		s.turn, s.active, s.idleSince = "", false, time.Time{}
		// Codex may start a queued submission itself immediately after this
		// event. Give that handoff priority and recheck before detaching.
		s.after = time.Now().Add(150 * time.Millisecond)
		if turn["status"] != "completed" {
			if req := s.pending(); req != nil {
				s.request = str(req["request"])
				s.phase = "cancelled"
			}
		}
		s.save()
	case "thread/closed":
		b.drop(id)
	}
}

func (b *bridge) rpc(method string, p Obj) Obj {
	if b.dead || !time.Now().Before(b.deadline) {
		return nil
	}
	b.seq++
	id := b.prefix + fmt.Sprint(b.seq)
	data, e := json.Marshal(Obj{"method": method, "id": id, "params": p})
	if e != nil {
		return nil
	}
	if _, e = b.input.Write(append(data, 10)); e != nil {
		b.dead = true
		return nil
	}
	timer := time.NewTimer(time.Until(b.deadline))
	defer timer.Stop()
	for {
		select {
		case <-timer.C:
			return nil
		case line, ok := <-b.server:
			if !ok {
				b.dead = true
				return nil
			}
			if bytes.Contains(line, []byte(id)) {
				v := decode(line)
				if v["id"] == id && v["method"] == nil {
					return obj(v["result"])
				}
			}
			b.fromServer(line)
		case line, ok := <-b.client:
			if !ok {
				b.dead = true
				return nil
			}
			b.fromClient(line)
			if b.yield && !b.reloading {
				return nil
			}
		}
	}
}
func (s *session) limits(mode string) (int, int) {
	models, _ := read(filepath.Join(home, "models_cache.json"))["models"].([]any)
	for _, item := range models {
		m := obj(item)
		if m["slug"] != s.model {
			continue
		}
		def, max, percent := number(m["context_window"]), number(m["max_context_window"]), number(m["effective_context_window_percent"])
		if def < 32000 || max < def || max > 100000000 || percent < 1 || percent > 100 {
			return 0, 0
		}
		window := def
		if mode == "on" {
			window = min(max, 1000000)
		} else if mode != "off" {
			return 0, 0
		}
		return window, window * percent / 100
	}
	return 0, 0
}
