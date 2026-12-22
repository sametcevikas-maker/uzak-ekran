package policy

import (
	"context"

	"go.uber.org/zap"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/status"
	"uzek.local/control-plane/internal/config"
	controlpb "uzek.local/control-plane/proto"
)

type GRPCServer struct {
	controlpb.UnimplementedPolicyServiceServer
	engine *Engine
	log    *zap.SugaredLogger
}

func NewGRPCServer(engine *Engine, log *zap.SugaredLogger) *GRPCServer {
	return &GRPCServer{
		engine: engine,
		log:    log,
	}
}

func (s *GRPCServer) GetPolicy(ctx context.Context, req *controlpb.GetPolicyRequest) (*controlpb.Policy, error) {
	p := s.engine.GetPolicy()

	rules := make([]*controlpb.ACLRule, len(p.Rules))
	for i, r := range p.Rules {
		rules[i] = &controlpb.ACLRule{
			Action:   r.Action,
			Src:      r.Src,
			Dst:      r.Dst,
			Ports:    r.Ports,
			Protocol: r.Protocol,
		}
	}

	return &controlpb.Policy{
		Rules:         rules,
		TagOwners:     p.TagOwners,
		SubnetRouters: p.SubnetRouters,
		ExitNodes:     p.ExitNodes,
	}, nil
}

func (s *GRPCServer) UpdatePolicy(ctx context.Context, req *controlpb.UpdatePolicyRequest) (*controlpb.Policy, error) {
	p := req.Policy

	rules := make([]config.ACLRule, len(p.Rules))
	for i, r := range p.Rules {
		rules[i] = config.ACLRule{
			Action:   r.Action,
			Src:      r.Src,
			Dst:      r.Dst,
			Ports:    r.Ports,
			Protocol: r.Protocol,
		}
	}

	policy := &Policy{
		Rules:         rules,
		TagOwners:     p.TagOwners,
		SubnetRouters: p.SubnetRouters,
		ExitNodes:     p.ExitNodes,
	}

	if err := s.engine.UpdatePolicy(policy); err != nil {
		return nil, status.Errorf(codes.Internal, "failed to update policy: %v", err)
	}

	return s.GetPolicy(ctx, &controlpb.GetPolicyRequest{})
}
