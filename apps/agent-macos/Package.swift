// swift-tools-version: 5.9
// The swift-tools-version declares the minimum version of Swift required to build this package.

import PackageDescription

let package = Package(
    name: "UzakEkranAgent",
    platforms: [
        .macOS(.v13)
    ],
    products: [
        .executable(name: "uzek-agent", targets: ["UzakEkranAgent"]),
        .library(name: "UzakEkranAgentCore", targets: ["UzakEkranAgentCore"]),
        .library(name: "UzakEkranAgentCapture", targets: ["UzakEkranAgentCapture"]),
        .library(name: "UzakEkranAgentInput", targets: ["UzakEkranAgentInput"]),
        .library(name: "UzakEkranAgentNetwork", targets: ["UzakEkranAgentNetwork"]),
    ],
    dependencies: [
        .package(url: "https://github.com/apple/swift-log.git", from: "1.5.0"),
        .package(url: "https://github.com/apple/swift-argument-parser.git", from: "1.2.0"),
        .package(url: "https://github.com/socketio/socket.io-client-swift.git", from: "16.0.0"),
        .package(url: "https://github.com/stasel/WebRTC.git", from: "124.0.0"),
    ],
    targets: [
        .executableTarget(
            name: "UzakEkranAgent",
            dependencies: [
                "UzakEkranAgentCore",
                "UzakEkranAgentCapture",
                "UzakEkranAgentInput",
                "UzakEkranAgentNetwork",
                .product(name: "Logging", package: "swift-log"),
                .product(name: "ArgumentParser", package: "swift-argument-parser"),
            ],
            path: "Sources/UzakEkranAgent"
        ),
        .target(
            name: "UzakEkranAgentCore",
            dependencies: [
                .product(name: "Logging", package: "swift-log"),
            ],
            path: "Sources/UzakEkranAgentCore"
        ),
        .target(
            name: "UzakEkranAgentCapture",
            dependencies: [
                "UzakEkranAgentCore",
                .product(name: "Logging", package: "swift-log"),
            ],
            path: "Sources/UzakEkranAgentCapture"
        ),
        .target(
            name: "UzakEkranAgentInput",
            dependencies: [
                "UzakEkranAgentCore",
                .product(name: "Logging", package: "swift-log"),
            ],
            path: "Sources/UzakEkranAgentInput"
        ),
        .target(
            name: "UzakEkranAgentNetwork",
            dependencies: [
                "UzakEkranAgentCore",
                "UzakEkranAgentCapture",
                "UzakEkranAgentInput",
                .product(name: "Logging", package: "swift-log"),
                .product(name: "WebRTC", package: "WebRTC"),
            ],
            path: "Sources/UzakEkranAgentNetwork"
        ),
        .testTarget(
            name: "UzakEkranAgentTests",
            dependencies: ["UzakEkranAgentCore"],
            path: "Tests"
        ),
    ]
)