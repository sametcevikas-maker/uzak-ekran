# Graph Report - Uzak_Ekran  (2026-11-26)

## Corpus Check
- cluster-only mode — file stats not available

## Summary
- 1421 nodes · 2606 edges · 85 communities (57 shown, 28 thin omitted)
- Extraction: 96% EXTRACTED · 4% INFERRED · 0% AMBIGUOUS · INFERRED: 117 edges (avg confidence: 0.8)
- Token cost: 0 input · 0 output

## Community Hubs (Navigation)
- page.tsx
- InputInjector
- InputInjectorImpl
- Program.cs
- default_acl
- default_acl
- UzakEkran.Agent
- DERPMap
- WgcCapturer
- panel/package.json
- WebRtcClient
- loki.yml
- AgentConfig
- telemetry.go
- Manager
- control-plane/internal/config/config.go
- AgentConfig
- dependencies
- Registry
- Node
- ScreenCapturer
- AutoUpdater
- .GetPolicy
- GetPeersResponse
- derp/config.yaml
- package.json
- google.golang.org/grpc.CallOption
- derp.yaml
- context.Context
- Policy
- Server
- compilerOptions
- google.golang.org/protobuf/runtime/protoimpl.MessageState
- pipeline
- Program.Main
- go.uber.org/zap.SugaredLogger
- UnimplementedDERPServiceServer
- utils.ts
- RegisterNodeRequest
- node.go
- promtail.yml
- ScreenCapturer.swift
- file_control_proto_rawDescGZIP
- Task
- UnimplementedNodeServiceServer
- derp/internal/config/config.go
- prometheus.yml
- GetNodeRequest
- control-plane
- ACLRule
- DERPNode
- control.pb.go
- panel
- healthcheck
- LogLevel
- CaptureConfig
- ListNodesRequest
- scripts
- grafana
- volumes
- HeartbeatRequest
- ListNodesResponse
- RegisterNodeResponse
- CapturedFrame
- NetworkConfig
- loki
- prometheus
- promtail
- scripts
- services
- derp
- postgres
- redis
- next
- next.config.js
- Package.swift
- uzek.local/control-plane
- uzek.local/derp

## God Nodes (most connected - your core abstractions)
1. `InputInjector` - 34 edges
2. `Node` - 33 edges
3. `WebRtcClient` - 32 edges
4. `RegisterNodeRequest` - 27 edges
5. `WgcCapturer` - 27 edges
6. `useAppStore` - 26 edges
7. `DERPMap` - 25 edges
8. `Registry` - 23 edges
9. `AgentConfig` - 21 edges
10. `file_control_proto_rawDescGZIP()` - 21 edges

## Surprising Connections (you probably didn't know these)
- `@types/node@^20.12.0` --declares--> `@types/node`  [EXTRACTED]
  apps/panel/package.json → package.json
- `typescript@^5.4.0` --declares--> `typescript`  [EXTRACTED]
  apps/panel/package.json → package.json
- `NewGRPCServer()` --references--> `Manager`  [EXTRACTED]
  apps/control-plane/internal/node/grpc.go → apps/control-plane/internal/auth/auth.go
- `GRPCServer` --references--> `Manager`  [EXTRACTED]
  apps/control-plane/internal/node/grpc.go → apps/control-plane/internal/auth/auth.go
- `NewManager()` --references--> `AuthConfig`  [EXTRACTED]
  apps/control-plane/internal/auth/auth.go → apps/control-plane/internal/config/config.go

## Import Cycles
- None detected.

## Communities (85 total, 28 thin omitted)

### Community 0 - "page.tsx"
Cohesion: 0.08
Nodes (52): inter, metadata, RootLayout(), AuthScreen(), Dashboard(), ClipboardItem(), ClipboardPanel(), ComputerCard() (+44 more)

### Community 1 - "InputInjector"
Cohesion: 0.08
Nodes (18): IInputInjector, InputInjector, DPI_AWARENESS_CONTEXT, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, HARDWAREINPUT, INPUT, INPUT_UNION, InputEvent (+10 more)

### Community 2 - "InputInjectorImpl"
Cohesion: 0.08
Nodes (11): InputInjector, InputInjectorImpl, MouseButton, .cgMouseButton, left, middle, right, QueuedEvent (+3 more)

### Community 3 - "Program.cs"
Cohesion: 0.08
Nodes (14): InputMessageType, KeyDown, KeyUp, MouseDown, MouseMove, MouseUp, MouseWheel, Text (+6 more)

### Community 4 - "default_acl"
Cohesion: 0.05
Nodes (40): auth, issuer, jwt_secret, refresh_expiry, token_expiry, action, dst, ports (+32 more)

### Community 5 - "default_acl"
Cohesion: 0.05
Nodes (40): auth, issuer, jwt_secret, refresh_expiry, token_expiry, action, dst, ports (+32 more)

### Community 6 - "UzakEkran.Agent"
Cohesion: 0.09
Nodes (39): UzakEkran.Agent.Capture, Microsoft.Extensions.Logging.Abstractions (8.0.1), UzakEkran.Agent.Core, Microsoft.Extensions.Logging.Abstractions (8.0.1), Microsoft.Extensions.Options (8.0.2), UzakEkran.Agent.Input, Microsoft.Extensions.Logging.Abstractions (8.0.1), Microsoft.Extensions.Options (8.0.2) (+31 more)

### Community 7 - "DERPMap"
Cohesion: 0.09
Nodes (7): NewDERPServiceClient(), NewNodeServiceClient(), DERPMap, DERPServiceClient, dERPServiceClient, GetMapRequest, UpdateMapRequest

### Community 8 - "WgcCapturer"
Cohesion: 0.07
Nodes (16): CapturedFrame, DirtyRegions, FrameNumber, Height, Texture, Timestamp, Width, DirtyRegion (+8 more)

### Community 10 - "panel/package.json"
Cohesion: 0.09
Nodes (30): devDependencies, autoprefixer@^10.4.0, eslint@^8.57.0, eslint-config-next@^14.2.0, jest@^29.7.0, postcss@^8.4.0, prettier@^3.3.0, prettier-plugin-tailwindcss@^0.6.0 (+22 more)

### Community 11 - "WebRtcClient"
Cohesion: 0.11
Nodes (5): SignalingMessage, Payload, PeerId, Type, WebRtcClient

### Community 12 - "loki.yml"
Cohesion: 0.07
Nodes (28): auth_enabled, common, path_prefix, replication_factor, ring, storage, from, index (+20 more)

### Community 13 - "AgentConfig"
Cohesion: 0.16
Nodes (8): AgentConfig, CaptureConfig, InputConfig, LoggingConfig, NetworkConfig, UpdaterConfig, Foundation, Logging

### Community 14 - "telemetry.go"
Cohesion: 0.10
Nodes (6): New(), Init(), main(), Config, Config, Telemetry

### Community 15 - "Manager"
Cohesion: 0.16
Nodes (13): NewManager(), GetMapHandler(), DeleteNodeHandler(), GetNodeHandler(), ListNodesHandler(), RegisterNodeHandler(), WebSocketHandler(), GetPolicyHandler() (+5 more)

### Community 16 - "control-plane/internal/config/config.go"
Cohesion: 0.13
Nodes (16): Default(), Config, ServerConfig, TLSConfig, Load(), NewGRPCServer(), NewEngine(), ACLRule (+8 more)

### Community 17 - "AgentConfig"
Cohesion: 0.09
Nodes (23): AgentConfig, Capture, ControlPlaneGrpcUrl, ControlPlaneUrl, Input, Logging, Network, NodeId (+15 more)

### Community 18 - "dependencies"
Cohesion: 0.09
Nodes (23): dependencies, date-fns@^3.6.0, file-saver@^2.0.5, jszip@^3.10.0, lucide-react@^0.400.0, react@^18.3.0, react-dom@^18.3.0, react-dropzone@^14.2.0 (+15 more)

### Community 19 - "Registry"
Cohesion: 0.15
Nodes (5): NewGRPCServer(), toProtoNode(), GRPCServer, Node, Registry

### Community 21 - "ScreenCapturer"
Cohesion: 0.15
Nodes (3): Capturer, ScreenCapturer, StreamOutput

### Community 22 - "AutoUpdater"
Cohesion: 0.14
Nodes (8): AutoUpdater, UpdateInfo, DownloadUrl, HasUpdate, ReleaseDate, ReleaseNotes, Signature, Version

### Community 23 - ".GetPolicy"
Cohesion: 0.18
Nodes (4): NewPolicyServiceClient(), PolicyServiceClient, policyServiceClient, UnimplementedPolicyServiceServer

### Community 25 - "derp/config.yaml"
Cohesion: 0.11
Nodes (18): metrics, enabled, port, private_key, region, code, id, name (+10 more)

### Community 26 - "package.json"
Cohesion: 0.13
Nodes (18): @types/node@^20.12.0, typescript@^5.4.0, devDependencies, prettier@^3.3.0, turbo@^2.0.0, @types/node@^22.0.0, typescript@^5.5.0, engines (+10 more)

### Community 28 - "derp.yaml"
Cohesion: 0.11
Nodes (18): metrics, enabled, port, private_key, region, code, id, name (+10 more)

### Community 29 - "context.Context"
Cohesion: 0.24
Nodes (10): _DERPService_GetMap_Handler(), _DERPService_UpdateMap_Handler(), _NodeService_DeleteNode_Handler(), _NodeService_GetNode_Handler(), _NodeService_GetPeers_Handler(), _NodeService_Heartbeat_Handler(), _NodeService_ListNodes_Handler(), _NodeService_RegisterNode_Handler() (+2 more)

### Community 31 - "Server"
Cohesion: 0.23
Nodes (4): NewHTTPHandler(), Client, HTTPHandler, Server

### Community 32 - "compilerOptions"
Cohesion: 0.11
Nodes (17): compilerOptions, allowJs, esModuleInterop, incremental, isolatedModules, jsx, lib, module (+9 more)

### Community 33 - "google.golang.org/protobuf/runtime/protoimpl.MessageState"
Cohesion: 0.14
Nodes (3): DeleteNodeRequest, GetPeersRequest, GetPolicyRequest

### Community 34 - "pipeline"
Cohesion: 0.11
Nodes (17): dependsOn, outputs, cache, persistent, outputs, globalDependencies, globalEnv, outputs (+9 more)

### Community 35 - "Program.Main"
Cohesion: 0.15
Nodes (7): UpdaterConfig, AutoUpdate, Channel, CheckIntervalHours, PublicKey, UpdateUrl, AgentHostedService

### Community 36 - "go.uber.org/zap.SugaredLogger"
Cohesion: 0.21
Nodes (10): NewMapManager(), NewGRPCServer(), NewHandler(), DERPConfig, GRPCServer, Map, MapManager, Node (+2 more)

### Community 37 - "UnimplementedDERPServiceServer"
Cohesion: 0.12
Nodes (8): RegisterDERPServiceServer(), RegisterNodeServiceServer(), RegisterPolicyServiceServer(), DERPServiceServer, PolicyServiceServer, UnimplementedDERPServiceServer, UnsafeDERPServiceServer, UnsafePolicyServiceServer

### Community 38 - "utils.ts"
Cohesion: 0.14
Nodes (8): clsx@^2.1.0, tailwind-merge@^2.3.0, formatDate(), formatRelativeTime(), retry(), sleep(), clsx, tailwind-merge

### Community 40 - "node.go"
Cohesion: 0.16
Nodes (5): mustMarshal(), NewRegistry(), NewServer(), WSMessage, Config

### Community 41 - "promtail.yml"
Cohesion: 0.13
Nodes (14): clients, url, job, __path__, positions, filename, scrape_configs, job_name (+6 more)

### Community 42 - "ScreenCapturer.swift"
Cohesion: 0.14
Nodes (10): CaptureError, configurationFailed, .errorDescription, noDisplayFound, permissionDenied, streamFailed, CoreMedia, CoreVideo (+2 more)

### Community 45 - "UnimplementedNodeServiceServer"
Cohesion: 0.19
Nodes (3): NodeServiceServer, UnimplementedNodeServiceServer, UnsafeNodeServiceServer

### Community 46 - "derp/internal/config/config.go"
Cohesion: 0.26
Nodes (7): Default(), Config, ServerConfig, TLSConfig, Load(), MetricsConfig, RegionConfig

### Community 47 - "prometheus.yml"
Cohesion: 0.18
Nodes (11): alerting, alertmanagers, static_configs, global, evaluation_interval, scrape_interval, rule_files, scrape_configs (+3 more)

### Community 49 - "control-plane"
Cohesion: 0.22
Nodes (11): context, dockerfile, build, environment, networks, ports, restart, volumes (+3 more)

### Community 53 - "panel"
Cohesion: 0.20
Nodes (10): condition, control-plane, derp, condition, depends_on, environment, networks, ports (+2 more)

### Community 54 - "healthcheck"
Cohesion: 0.51
Nodes (10): healthcheck, healthcheck, interval, retries, start_period, test, timeout, healthcheck (+2 more)

### Community 55 - "LogLevel"
Cohesion: 0.22
Nodes (8): LogLevel, critical, debug, error, info, .swiftLogLevel, trace, warning

### Community 56 - "CaptureConfig"
Cohesion: 0.22
Nodes (9): CaptureConfig, CursorCapture, DirtyRegionTracking, HardwareEncoding, KeyframeInterval, MaxBitrateKbps, MinBitrateKbps, PreferredCodec (+1 more)

### Community 58 - "scripts"
Cohesion: 0.25
Nodes (8): scripts, build, dev, lint, start, test, test:watch, type-check

### Community 60 - "grafana"
Cohesion: 0.25
Nodes (8): depends_on, environment, image, networks, ports, restart, volumes, grafana

### Community 61 - "volumes"
Cohesion: 0.25
Nodes (8): volumes, control-plane-data, derp-certs, grafana-data, loki-data, postgres-data, prometheus-data, redis-data

### Community 66 - "NetworkConfig"
Cohesion: 0.29
Nodes (7): NetworkConfig, DerpServers, IceTimeoutMs, MaxReconnectAttempts, PreferIpv6, ReconnectIntervalMs, StunServers

### Community 67 - "loki"
Cohesion: 0.29
Nodes (7): command, image, networks, ports, restart, volumes, loki

### Community 68 - "prometheus"
Cohesion: 0.29
Nodes (7): command, image, networks, ports, restart, volumes, prometheus

### Community 69 - "promtail"
Cohesion: 0.29
Nodes (7): command, depends_on, image, networks, restart, volumes, promtail

### Community 70 - "scripts"
Cohesion: 0.29
Nodes (7): scripts, build, dev, format, format:check, lint, test

### Community 72 - "services"
Cohesion: 0.33
Nodes (5): networks, uzek-network, services, driver, version

### Community 73 - "derp"
Cohesion: 0.33
Nodes (6): environment, networks, ports, restart, volumes, derp

### Community 74 - "postgres"
Cohesion: 0.33
Nodes (6): environment, image, networks, restart, volumes, postgres

### Community 75 - "redis"
Cohesion: 0.33
Nodes (6): command, image, networks, restart, volumes, redis

## Knowledge Gaps
- **131 isolated node(s):** `DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2`, `Input`, `Timestamp`, `Left`, `Middle` (+126 more)
  These have ≤1 connection - possible missing edges. (Counts symbols only; 641 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **28 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `ACLRule` connect `ACLRule` to `google.golang.org/protobuf/runtime/protoimpl.MessageState`, `control.pb.go`?**
  _High betweenness centrality (0.009) - this node is a cross-community bridge._
- **What connects `DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2`, `Input`, `Timestamp` to the rest of the system?**
  _131 weakly-connected nodes found - possible missing edges._
- **Should `page.tsx` be split into smaller, more focused modules?**
  _Cohesion score 0.08020344287949922 - nodes in this community are weakly interconnected._
- **Why does `UpdateMapRequest` connect `DERPMap` to `google.golang.org/protobuf/runtime/protoimpl.MessageState`, `control.pb.go`?**
  _High betweenness centrality (0.008) - this node is a cross-community bridge._
- **Should `InputInjector` be split into smaller, more focused modules?**
  _Cohesion score 0.07896575821104122 - nodes in this community are weakly interconnected._
- **Why does `HeartbeatResponse` connect `file_control_proto_rawDescGZIP` to `google.golang.org/protobuf/runtime/protoimpl.MessageState`, `UnimplementedNodeServiceServer`, `control.pb.go`, `google.golang.org/grpc.CallOption`, `context.Context`?**
  _High betweenness centrality (0.008) - this node is a cross-community bridge._
- **Should `InputInjectorImpl` be split into smaller, more focused modules?**
  _Cohesion score 0.0841813135985199 - nodes in this community are weakly interconnected._