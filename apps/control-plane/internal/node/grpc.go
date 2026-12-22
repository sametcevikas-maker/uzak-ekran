package node

import (
	"context"
	"errors"

	"go.uber.org/zap"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/status"
	"google.golang.org/protobuf/types/known/emptypb"
	"google.golang.org/protobuf/types/known/timestamppb"
	"uzek.local/control-plane/internal/auth"
	controlpb "uzek.local/control-plane/proto"
)

type GRPCServer struct {
	controlpb.UnimplementedNodeServiceServer
	registry *Registry
	authMgr  *auth.Manager
	log      *zap.SugaredLogger
}

func NewGRPCServer(registry *Registry, authMgr *auth.Manager, log *zap.SugaredLogger) *GRPCServer {
	return &GRPCServer{
		registry: registry,
		authMgr:  authMgr,
		log:      log,
	}
}

func (s *GRPCServer) RegisterNode(ctx context.Context, req *controlpb.RegisterNodeRequest) (*controlpb.RegisterNodeResponse, error) {
	// Registering through gRPC sets tags (which the mesh ACL trusts) and can
	// update a node by its public key, so only panel users may do it. Agents
	// enroll through POST /api/v1/register.
	if claims, ok := auth.ClaimsFromContext(ctx); !ok || claims.Kind != auth.KindUser {
		return nil, status.Error(codes.PermissionDenied, "RegisterNode needs a panel user token")
	}
	node, err := s.registry.Register(ctx, req)
	if err != nil {
		return nil, status.Errorf(codes.Internal, "failed to register node: %v", err)
	}

	isNew := node.RegisteredAt.Equal(node.LastSeen)
	return &controlpb.RegisterNodeResponse{
		Node:  toProtoNode(node),
		IsNew: isNew,
	}, nil
}

func (s *GRPCServer) Heartbeat(ctx context.Context, req *controlpb.HeartbeatRequest) (*controlpb.HeartbeatResponse, error) {
	// A node may only report for itself.
	if claims, ok := auth.ClaimsFromContext(ctx); !ok || (claims.Kind == auth.KindNode && claims.NodeID != req.NodeId) {
		return nil, status.Error(codes.PermissionDenied, "a node may only send its own heartbeat")
	}
	err := s.registry.Heartbeat(ctx, req.NodeId, req.Endpoints)
	if err != nil {
		return nil, status.Errorf(codes.NotFound, "node not found: %v", err)
	}
	return &controlpb.HeartbeatResponse{Ok: true}, nil
}

func (s *GRPCServer) GetNode(ctx context.Context, req *controlpb.GetNodeRequest) (*controlpb.Node, error) {
	node, ok := s.registry.Get(req.NodeId)
	if !ok {
		return nil, status.Errorf(codes.NotFound, "node not found")
	}
	return toProtoNode(node), nil
}

func (s *GRPCServer) ListNodes(ctx context.Context, req *controlpb.ListNodesRequest) (*controlpb.ListNodesResponse, error) {
	var nodes []*Node
	if req.OnlineOnly {
		nodes = s.registry.ListOnline()
	} else {
		nodes = s.registry.List()
	}

	protoNodes := make([]*controlpb.Node, len(nodes))
	for i, n := range nodes {
		protoNodes[i] = toProtoNode(n)
	}

	return &controlpb.ListNodesResponse{
		Nodes: protoNodes,
	}, nil
}

func (s *GRPCServer) DeleteNode(ctx context.Context, req *controlpb.DeleteNodeRequest) (*emptypb.Empty, error) {
	// Deleting blocks the node from enrolling again: panel users only.
	claims, ok := auth.ClaimsFromContext(ctx)
	if !ok || claims.Kind != auth.KindUser {
		return nil, status.Error(codes.PermissionDenied, "DeleteNode needs a panel user token")
	}
	if err := s.registry.Delete(req.NodeId, claims.Email); errors.Is(err, ErrNodeNotFound) {
		return nil, status.Errorf(codes.NotFound, "node not found")
	} else if err != nil {
		return nil, status.Errorf(codes.Internal, "failed to delete node: %v", err)
	}
	return &emptypb.Empty{}, nil
}

func (s *GRPCServer) GetPeers(ctx context.Context, req *controlpb.GetPeersRequest) (*controlpb.GetPeersResponse, error) {
	nodes := s.registry.ListOnline()
	protoNodes := make([]*controlpb.Node, len(nodes))
	for i, n := range nodes {
		protoNodes[i] = toProtoNode(n)
	}
	return &controlpb.GetPeersResponse{
		Peers: protoNodes,
	}, nil
}

func toProtoNode(n *Node) *controlpb.Node {
	return &controlpb.Node{
		Id:           n.ID,
		PublicKey:    n.PublicKey,
		Name:         n.Name,
		Hostname:     n.Hostname,
		Os:           n.OS,
		Arch:         n.Arch,
		Version:      n.Version,
		Endpoints:    n.Endpoints,
		DerpRegion:   n.DERPRegion,
		Tags:         n.Tags,
		Capabilities: n.Capabilities,
		Metadata:     n.Metadata,
		RegisteredAt: timestamppb.New(n.RegisteredAt),
		LastSeen:     timestamppb.New(n.LastSeen),
		Online:       n.Online,
	}
}
