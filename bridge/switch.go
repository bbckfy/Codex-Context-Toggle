package main

import (
	"path/filepath"
	"reflect"
	"time"
)

func (s *session) pending() Obj {
	r := read(filepath.Join(dir, s.id+".request"))
	token := str(r["request"])
	if token == s.request || r["instance"] != s.instance || !valid.MatchString(token) || r["action"] == "cancel" {
		return nil
	}
	return r
}

// Apply consumes the initiating turn only if it has taken responsibility
// for forwarding it. No code in the adapter creates or retries user input.
func (b *bridge) apply(s *session, first []byte) bool {
	request := s.pending()
	if request == nil || s.busy() || s.queueCalls > 0 || b.locked != "" {
		return false
	}
	b.locked = s.id
	if first != nil {
		b.held = append(b.held, first)
	}
	defer func() {
		b.locked, b.reloading, b.yield = "", false, false
		pending := b.held
		b.held = nil
		for _, line := range pending {
			b.forward(line, decode(line))
		}
	}()
	b.switchIdle(s, request)
	return true
}

func (b *bridge) switchIdle(s *session, request Obj) {
	token := str(request["request"])
	failed := func(reason string) { s.request = token; s.phaseIs(reason) }
	if age := time.Now().Unix() - int64(number(request["at"])); age > 3600 || age < -60 {
		failed("expired")
		return
	}
	w, expected := s.limits(str(request["action"]))
	if w == 0 || s.used <= 0 || request["model"] != s.model {
		failed("missing_measurement")
		return
	}
	if s.phase == "awaiting_readback" && s.expected == expected {
		s.request = token
		s.save()
		return
	}
	if s.loaded == expected && s.actual == expected && s.phase != "settings_unconfirmed" {
		s.request = token
		s.expected = expected
		s.phaseIs("verified")
		return
	}
	if s.used+16000 >= min(expected, w*9/10) {
		failed("insufficient_space")
		return
	}

	// A queue/add can race turn/completed. An empty queue and an idle
	// snapshot are both required. Do not consume the toggle when native
	// work wins the race. The next idle tick will pick it up.
	generation := s.epoch
	changed := func() bool { return b.dead || b.yield || s.busy() || b.threads[s.id] != s || s.epoch != generation }
	b.deadline = time.Now().Add(900 * time.Millisecond)
	queue := b.rpc("thread/queue/list", Obj{"threadId": s.id, "limit": 1})
	if changed() {
		return
	}
	data, ok := queue["data"].([]any)
	if !ok {
		failed("queue_unconfirmed")
		return
	}
	if len(data) > 0 || str(queue["nextCursor"]) != "" {
		if !s.queued {
			s.queued = true
			s.save()
		}
		s.after = time.Now().Add(1200 * time.Millisecond)
		return
	}
	s.queued = false
	before := b.rpc("thread/resume", Obj{"threadId": s.id, "excludeTurns": true})
	if changed() || str(s.pending()["request"]) != token {
		return
	}
	t := obj(before["thread"])
	if t["id"] == s.id && obj(t["status"])["type"] == "active" {
		s.queued = true
		s.after = time.Now().Add(600 * time.Millisecond)
		s.save()
		return
	}
	if t["id"] != s.id || obj(t["status"])["type"] != "idle" || t["ephemeral"] == true || t["canAcceptDirectInput"] == false || before["model"] != s.model || before["approvalPolicy"] == nil || before["sandbox"] == nil {
		failed("not_idle")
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
			failed("unknown_permissions")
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

	// Bound the entire reload, not each RPC. Only a failed reattachment
	// gets an extra recovery deadline. Other threads continue to flow.
	s.request = token
	s.expected = expected
	s.phaseIs("applying")
	b.reloading = true
	b.deadline = time.Now().Add(4 * time.Second)
	if b.rpc("thread/unsubscribe", Obj{"threadId": s.id})["status"] != "unsubscribed" {
		b.deadline = time.Now().Add(1500 * time.Millisecond)
		resume["config"] = original
		if b.rpc("thread/resume", resume) == nil || b.rpc("thread/settings/update", restore) == nil {
			s.loaded = 0
			s.phaseIs("resume_failed")
			return
		}
		s.phaseIs("detach_failed")
		return
	}
	after := b.rpc("thread/resume", resume)
	if obj(after["thread"])["id"] != s.id {
		b.deadline = time.Now().Add(1500 * time.Millisecond)
		resume["config"] = original
		if b.rpc("thread/resume", resume) != nil && b.rpc("thread/settings/update", restore) != nil {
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
