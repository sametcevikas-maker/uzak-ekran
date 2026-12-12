package policy

import (
	"errors"
	"fmt"
	"slices"
	"sync"

	"go.uber.org/zap"
	"uzek.local/control-plane/internal/config"
)

// ErrInvalidPolicy wraps validation errors from UpdatePolicy.
var ErrInvalidPolicy = errors.New("invalid policy")

type Engine struct {
	mu       sync.RWMutex
	config   config.PolicyConfig
	log      *zap.SugaredLogger
	validate func([]config.ACLRule) error
	onChange func()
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

func (e *Engine) GetPolicy() *Policy {
	e.mu.RLock()
	defer e.mu.RUnlock()
	return &Policy{
		Rules:         slices.Clone(e.config.DefaultACL),
		TagOwners:     e.config.TagOwners,
		SubnetRouters: slices.Clone(e.config.SubnetRouters),
		ExitNodes:     slices.Clone(e.config.ExitNodes),
	}
}

// Rules returns a copy of the ACL rules.
func (e *Engine) Rules() []config.ACLRule {
	e.mu.RLock()
	defer e.mu.RUnlock()
	return slices.Clone(e.config.DefaultACL)
}

func (e *Engine) UpdatePolicy(policy *Policy) error {
	e.mu.Lock()
	if e.validate != nil {
		if err := e.validate(policy.Rules); err != nil {
			e.mu.Unlock()
			return fmt.Errorf("%w: %v", ErrInvalidPolicy, err)
		}
	}
	e.config.DefaultACL = slices.Clone(policy.Rules)
	e.config.TagOwners = policy.TagOwners
	e.config.SubnetRouters = slices.Clone(policy.SubnetRouters)
	e.config.ExitNodes = slices.Clone(policy.ExitNodes)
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
