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
	"reflect"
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
	if tmp.Close() == nil && e == nil {
		os.Rename(tmp.Name(), path)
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
func main() {
	home = os.Getenv("CODEX_HOME")
	if home == "" {
		user, _ := os.UserHomeDir()
		home = filepath.Join(user, ".codex")
	}
	dir = filepath.Join(home, "context-toggle", "live")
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
	b := &bridge{input: input, client: lines(os.Stdin), server: lines(output), threads: map[string]*session{}, calls: map[string]Obj{}, prefix: "context-switch-" + nonce() + "-"}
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
	starting                            bool
	normal, extended                    int
	lastFocus                           int64
}

// This is the entire on-disk state shared with the widget. Never serialize
// the RPC seed, provider configuration, instructions or message contents.
func (s *session) save() {
	store(filepath.Join(dir, s.id+".json"), Obj{
		"instance": s.instance,
		"pid":      os.Getpid(), "model": s.model, "phase": s.phase, "request": s.request,
		"used": s.used, "observed": s.actual, "loaded": s.loaded, "expected": s.expected,
		"at":         time.Now().Unix(),
		"idleSwitch": true, "running": s.starting || s.turn != "",
		"normal": s.normal, "extended": s.extended, "focused": s.lastFocus})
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
	input          io.WriteCloser
	client, server <-chan []byte
	threads        map[string]*session
	calls          map[string]Obj
	starts         map[string]*session
	prefix, locked string
	held           [][]byte
	waiting        []*session
	seq            int
	dead           bool
}

func decode(line []byte) Obj { var o Obj; json.Unmarshal(line, &o); return o }
func (b *bridge) run() {
	b.starts = map[string]*session{}
	tick := time.NewTicker(300 * time.Millisecond)
	defer tick.Stop()
	var last time.Time
	for !b.dead {
		if len(b.waiting) > 0 {
			s := b.waiting[0]
			b.waiting = b.waiting[1:]
			if !s.starting && s.turn == "" && b.threads[s.id] == s {
				b.apply(s)
			}
			continue
		}
		select {
		case <-tick.C:
			// The UI commits by atomic rename. A single directory timestamp
			// check is enough when no switches were clicked.
			info, err := os.Stat(dir)
			if err != nil || last.Equal(info.ModTime()) {
				continue
			}
			last = info.ModTime()
			for _, s := range b.threads {
				if !s.starting && s.turn == "" {
					b.waiting = append(b.waiting, s)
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

const fields = "config baseInstructions developerInstructions useSearchMcp personality"

func (b *bridge) fromClient(line []byte) {
	v := decode(line)
	m := str(v["method"])
	p := obj(v["params"])
	id := str(p["threadId"])
	if b.locked != "" && id == b.locked && m != "" {
		b.held = append(b.held, line)
		return
	}
	if m == "thread/start" || m == "thread/resume" || m == "thread/fork" {
		b.calls[fmt.Sprint(v["id"])] = selectKeys(p, fields)
	}
	if m == "thread/unsubscribe" || m == "thread/archive" || m == "thread/delete" {
		b.drop(id)
	}
	if m == "turn/start" {
		if s := b.threads[id]; s != nil {
			if b.locked == "" && s.turn == "" && !s.starting && len(b.held) == 0 {
				b.apply(s)
			}
			s.setModel(str(p["model"]))
			s.lastFocus = time.Now().UnixMilli()
			s.starting = true
			b.starts[fmt.Sprint(v["id"])] = s
			s.save()
		}
	}
	if _, err := b.input.Write(line); err != nil {
		b.dead = true
	}
}
func (b *bridge) fromServer(line []byte) {
	// Forward all desktop traffic byte-for-byte except our private RPC replies.
	if !bytes.Contains(line, []byte(b.prefix)) && !bytes.Contains(line, []byte("thread/")) && !bytes.Contains(line, []byte("turn/")) && len(b.calls) == 0 && len(b.starts) == 0 {
		if _, e := os.Stdout.Write(line); e != nil {
			b.dead = true
		}
		return
	}
	v := decode(line)
	m := str(v["method"])
	if m == "" && strings.HasPrefix(str(v["id"]), b.prefix) {
		return
	}
	if _, e := os.Stdout.Write(line); e != nil {
		b.dead = true
		return
	}
	if m == "" && v["id"] != nil {
		k := fmt.Sprint(v["id"])
		if s, ok := b.starts[k]; ok {
			delete(b.starts, k)
			if v["error"] != nil {
				s.starting = false
				s.save()
			}
		}
		if seed, ok := b.calls[k]; ok {
			delete(b.calls, k)
			r := obj(v["result"])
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
			if s.lastFocus == 0 {
				s.lastFocus = time.Now().UnixMilli()
			}
			s.save()
		}
		return
	}
	p := obj(v["params"])
	id := str(p["threadId"])
	s := b.threads[id]
	if s == nil || b.locked == id {
		return
	}
	switch m {
	case "thread/settings/updated":
		ts := obj(p["threadSettings"])
		s.settings = selectKeys(ts, "summary environments")
		s.setModel(str(ts["model"]))
	case "turn/started":
		s.starting = false
		s.turn = str(obj(p["turn"])["id"])
		s.save()
	case "thread/tokenUsage/updated":
		// Historical usage on resume is useful for the shrink guard. Never
		// treat the old budget as confirmation of a fresh runtime window.
		if s.turn == "" && s.actual == 0 && s.phase == "ready" {
			if n := number(obj(obj(p["tokenUsage"])["last"])["totalTokens"]); n > 0 {
				s.used = n
				s.save()
			}
		}
		if s.turn == "" || s.turn != str(p["turnId"]) {
			return
		}
		u := obj(p["tokenUsage"])
		w := number(u["modelContextWindow"])
		usage := number(obj(u["last"])["totalTokens"])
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
		s.turn = ""
		s.starting = false
		s.save()
		if obj(p["turn"])["status"] == "completed" {
			b.waiting = append(b.waiting, s)
		} else if req := read(filepath.Join(dir, s.id+".request")); req["instance"] == s.instance && str(req["request"]) != s.request {
			s.request = str(req["request"])
			s.phaseIs("cancelled")
		}
	case "thread/closed":
		b.drop(id)
	}
}
func (b *bridge) rpc(method string, p Obj) Obj {
	b.seq++
	id := b.prefix + fmt.Sprint(b.seq)
	data, e := json.Marshal(Obj{"method": method, "id": id, "params": p})
	if e != nil {
		return nil
	}
	if _, e = b.input.Write(append(data, 10)); e != nil {
		return nil
	}
	timer := time.NewTimer(8 * time.Second)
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
func (b *bridge) apply(s *session) {
	request := read(filepath.Join(dir, s.id+".request"))
	token := str(request["request"])
	if token == "" || token == s.request || request["instance"] != s.instance || !valid.MatchString(token) {
		return
	}
	s.request = token
	if age := time.Now().Unix() - int64(number(request["at"])); age > 3600 || age < -60 {
		s.phaseIs("expired")
		return
	}
	w, expected := s.limits(str(request["action"]))
	if w == 0 || s.used <= 0 || request["model"] != s.model {
		s.phaseIs("missing_measurement")
		return
	}
	if s.phase == "awaiting_readback" && s.expected == expected {
		s.save()
		return
	}
	if s.loaded == expected && s.actual == expected && s.phase != "settings_unconfirmed" {
		s.expected = expected
		s.phaseIs("verified")
		return
	}
	if s.used+16000 >= min(expected, w*9/10) {
		s.phaseIs("insufficient_space")
		return
	}
	b.locked = s.id
	defer func() {
		b.locked = ""
		lines := b.held
		b.held = nil
		for _, line := range lines {
			b.fromClient(line)
		}
	}()
	s.expected = expected
	s.phaseIs("applying")
	before := b.rpc("thread/resume", Obj{"threadId": s.id, "excludeTurns": true})
	t := obj(before["thread"])
	if t["id"] != s.id || obj(t["status"])["type"] != "idle" || t["ephemeral"] == true || t["canAcceptDirectInput"] == false || before["model"] != s.model || before["approvalPolicy"] == nil || before["sandbox"] == nil {
		s.phaseIs("not_idle")
		return
	}
	resume := selectKeys(s.seed, fields)
	merge(resume, selectKeys(before, "model modelProvider cwd approvalPolicy approvalsReviewer serviceTier runtimeWorkspaceRoots"))
	if resume["serviceTier"] == nil {
		delete(resume, "serviceTier")
	}
	resume["threadId"] = s.id
	resume["excludeTurns"] = true
	restore := selectKeys(before, "collaborationMode disabledPluginIds")
	merge(restore, s.settings)
	restore["threadId"] = s.id
	if effort := before["reasoningEffort"]; effort != nil {
		restore["effort"] = effort
	}
	// Decline a legacy sandbox that cannot carry its full protection
	// through resume. Custom roots require a named profile.
	if profile := str(obj(before["activePermissionProfile"])["id"]); profile != "" {
		resume["permissions"] = profile
	} else {
		mode := map[string]string{"readOnly": "read-only", "workspaceWrite": "workspace-write", "dangerFullAccess": "danger-full-access"}[str(obj(before["sandbox"])["type"])]
		sandbox := obj(before["sandbox"])
		roots, _ := sandbox["writableRoots"].([]any)
		if mode == "" || len(roots) > 0 || sandbox["excludeTmpdirEnvVar"] == true || sandbox["excludeSlashTmp"] == true {
			s.phaseIs("unknown_permissions")
			return
		}
		resume["sandbox"] = mode
		restore["sandboxPolicy"] = before["sandbox"]
	}
	cfg := Obj{}
	merge(cfg, obj(resume["config"]))
	original := resume["config"]
	cfg["model_context_window"] = w
	cfg["model_auto_compact_token_limit"] = w * 9 / 10
	cfg["model_auto_compact_token_limit_scope"] = "total"
	resume["config"] = cfg
	if b.rpc("thread/unsubscribe", Obj{"threadId": s.id})["status"] != "unsubscribed" {
		b.rpc("thread/resume", Obj{"threadId": s.id, "excludeTurns": true})
		s.phaseIs("detach_failed")
		return
	}
	after := b.rpc("thread/resume", resume)
	if after == nil {
		resume["config"] = original
		if b.rpc("thread/resume", resume) != nil {
			b.rpc("thread/settings/update", restore)
			s.phaseIs("restored")
		} else {
			s.phaseIs("resume_failed")
		}
		return
	}
	if b.rpc("thread/settings/update", restore) == nil {
		s.loaded = 0
		s.phaseIs("settings_unconfirmed")
		return
	}
	check := b.rpc("thread/resume", Obj{"threadId": s.id, "excludeTurns": true})
	keys := "model modelProvider cwd approvalPolicy approvalsReviewer sandbox activePermissionProfile serviceTier disabledPluginIds"
	if before["serviceTier"] == nil && check["serviceTier"] == "default" {
		check["serviceTier"] = nil
	}
	if obj(check["thread"])["id"] != s.id || !reflect.DeepEqual(selectKeys(before, keys), selectKeys(check, keys)) {
		s.loaded = 0
		s.phaseIs("settings_unconfirmed")
		return
	}
	s.seed["config"] = cfg
	s.loaded = expected
	s.phaseIs("awaiting_readback")
}
