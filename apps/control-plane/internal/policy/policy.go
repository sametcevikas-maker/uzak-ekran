package policy

import (
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"slices"
	"sync"

	"go.uber.org/zap"
	"uzek.local/control-plane/internal/config"
)

// ErrInvalidPolicy wraps validation errors from UpdatePolicy.
var ErrInvalidPolicy = errors.New("invalid policy")

// SettingsKey is the setting the saved policy is kept under.
const SettingsKey = "policy"

// SettingsStore keeps small named values across restarts (ADR-005).
type SettingsStore interface {
	GetSetting(key string) (value string, found bool, err error)
	SetSetting(key, value string) error
}

type Engine struct {
	mu       sync.RWMutex
	config   config.PolicyConfig
	log      *zap.SugaredLogger
	validate func([]config.ACLRule) error
	onChange func()
	settings SettingsStore // nil: policy edits last until the next restart
}

func NewEngine(cfg config.PolicyConfig, log *zap.SugaredLogger) *Engine {
	return &Engine{
		config: cfg,
		log:    log,
	}
}

// SetValidator installs a check that UpdatePolicy runs on new rules.
func (e *Engine) SetValidator(fn func([]config.ACLRule) error) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.validate = fn
}

// SetOnChange installs a callback run after the policy changed.
func (e *Engine) SetOnChange(fn func()) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.onChange = fn
}

// SetSettings turns on saving: UpdatePolicy keeps the new policy in s. Call
// LoadSaved next.
func (e *Engine) SetSettings(s SettingsStore) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.settings = s
}

// LoadSaved replaces the configured policy (config.yaml, which is only the
// first value) with the one saved by an earlier UpdatePolicy. It reports
// whether there was one. A saved policy that no longer passes validation is
// not used: the configured one stays and the error says why.
func (e *Engine) LoadSaved() (bool, error) {
	e.mu.Lock()
	defer e.mu.Unlock()
	if e.settings == nil {
		return false, nil
	}
	raw, found, err := e.settings.GetSetting(SettingsKey)
	if err != nil {
		return false, fmt.Errorf("reading saved policy: %w", err)
	}
	if !found {
		return false, nil
	}
	var saved Policy
	if err := json.Unmarshal([]byte(raw), &saved); err != nil {
		return false, fmt.Errorf("saved policy is not valid JSON: %w", err)
	}
	if e.validate != nil {
		if err := e.validate(saved.Rules); err != nil {
			return false, fmt.Errorf("saved policy rejected: %w", err)
		}
	}
	e.apply(&saved)
	return true, nil
}

func (e *Engine) GetPolicy() *Policy {
	e.mu.RLock()
	defer e.mu.RUnlock()
	return &Policy{
		Rules:         cloneRules(e.config.DefaultACL),
		TagOwners:     maps.Clone(e.config.TagOwners),
		SubnetRouters: slices.Clone(e.config.SubnetRouters),
		ExitNodes:     slices.Clone(e.config.ExitNodes),
	}
}

// apply stores a deep copy of p: neither the caller nor anyone who later
// reads the policy may share its slices or map with the engine.
func (e *Engine) apply(p *Policy) {
	e.config.DefaultACL = cloneRules(p.Rules)
	e.config.TagOwners = maps.Clone(p.TagOwners)
	e.config.SubnetRouters = slices.Clone(p.SubnetRouters)
	e.config.ExitNodes = slices.Clone(p.ExitNodes)
}

func cloneRules(rules []config.ACLRule) []config.ACLRule {
	if rules == nil {
		return nil
	}
	out := make([]config.ACLRule, len(rules))
	for i, r := range rules {
		r.Src = slices.Clone(r.Src)
		r.Dst = slices.Clone(r.Dst)
		r.Ports = slices.Clone(r.Ports)
		out[i] = r
	}
	return out
}

// Rules returns a copy of the ACL rules.
func (e *Engine) Rules() []config.ACLRule {
	e.mu.RLock()
	defer e.mu.RUnlock()
	return cloneRules(e.config.DefaultACL)
}

func (e *Engine) UpdatePolicy(policy *Policy) error {
	e.mu.Lock()
	if e.validate != nil {
		if err := e.validate(policy.Rules); err != nil {
			e.mu.Unlock()
			return fmt.Errorf("%w: %v", ErrInvalidPolicy, err)
		}
	}
	// Save first: a policy that could not be saved must not look saved to
	// the user who just edited it.
	if e.settings != nil {
		raw, err := json.Marshal(policy)
		if err == nil {
			err = e.settings.SetSetting(SettingsKey, string(raw))
		}
		if err != nil {
			e.mu.Unlock()
			return fmt.Errorf("saving policy: %w", err)
		}
	}
	e.apply(policy)
	onChange := e.onChange
	e.mu.Unlock()
	e.log.Infow("Policy updated")
	if onChange != nil {
		onChange()
	}
	return nil
}

func (e *Engine) CheckAccess(src, dst string, port int, protocol string) bool {
	// TODO: Implement ACL evaluation
	return true
}

type Policy struct {
	Rules         []config.ACLRule  `json:"rules"`
	TagOwners     map[string]string `json:"tag_owners"`
	SubnetRouters []string          `json:"subnet_routers"`
	ExitNodes     []string          `json:"exit_nodes"`
}
