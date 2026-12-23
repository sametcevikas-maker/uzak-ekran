package derp

import (
	"context"

	"go.uber.org/zap"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/status"
	controlpb "uzek.local/control-plane/proto"
)

type GRPCServer struct {
	controlpb.UnimplementedDERPServiceServer
	mapManager *MapManager
	log        *zap.SugaredLogger
}

func NewGRPCServer(mapManager *MapManager, log *zap.SugaredLogger) *GRPCServer {
	return &GRPCServer{
		mapManager: mapManager,
		log:        log,
	}
}

func (s *GRPCServer) GetMap(ctx context.Context, req *controlpb.GetMapRequest) (*controlpb.DERPMap, error) {
	m := s.mapManager.GetMap()

	regions := make([]*controlpb.DERPRegion, len(m.Regions))
	for i, r := range m.Regions {
		nodes := make([]*controlpb.DERPNode, len(r.Nodes))
		for j, n := range r.Nodes {
			nodes[j] = &controlpb.DERPNode{
				Name:     n.Name,
				Hostname: n.HostName,
				Ipv4:     n.IPv4,
				Ipv6:     n.IPv6,
				Insecure: n.Insecure,
			}
		}
		regions[i] = &controlpb.DERPRegion{
			RegionId:   int32(r.RegionID),
			RegionCode: r.RegionCode,
			RegionName: r.RegionName,
			Nodes:      nodes,
		}
	}

	return &controlpb.DERPMap{
		Regions:       regions,
		DefaultRegion: m.DefaultRegion,
		StunServers:   m.STUNServers,
	}, nil
}

func (s *GRPCServer) UpdateMap(ctx context.Context, req *controlpb.UpdateMapRequest) (*controlpb.DERPMap, error) {
	// TODO: Implement map update
	return nil, status.Errorf(codes.Unimplemented, "not implemented")
}
