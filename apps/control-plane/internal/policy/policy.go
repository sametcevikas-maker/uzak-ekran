package policy

import (
	"go.uber.org/zap"
	"uzek.local/control-plane/internal/config"
)

type Engine struct {
	config config.PolicyConfig
	log    *zap.SugaredLogger
}

func NewEngine(cfg config.PolicyConfig, log *zap.SugaredLogger) *Engine {
	return &Engine{
		config: cfg,
		log:    log,
	}
}

func (e *Engine) GetPolicy() *Policy {
	return &Policy{
		Rules:         e.config.DefaultACL,
		TagOwners:     e.config.TagOwners,
		SubnetRouters: e.config.SubnetRouters,
		ExitNodes:     e.config.ExitNodes,
	}
}

func (e *Engine) UpdatePolicy(policy *Policy) error {
	e.config.DefaultACL = policy.Rules
	e.config.TagOwners = policy.TagOwners
	e.config.SubnetRouters = policy.SubnetRouters
	e.config.ExitNodes = policy.ExitNodes
	e.log.Infow("Policy updated")
	return nil
}

func (e *Engine) CheckAccess(src, dst string, port int, protocol string) bool {
	// TODO: Implement ACL evaluation
	return true
}

type Policy struct {
	Rules         []config.ACLRule    `json:"rules"`
	TagOwners     map[string]string   `json:"tag_owners"`
	SubnetRouters []string            `json:"subnet_routers"`
	ExitNodes     []string            `json:"exit_nodes"`
}