// swift-tools-version:6.0
import PackageDescription

// The Windows engine host: runs the shared MindWheel engine (KBEngine, in the kb repository's `core` package) as its
// own process, `mindmill-engine`, for the WinUI shell to talk to over a loopback WebSocket (kb's docs/engine-host.md).
// It builds and runs on macOS too, which is how it is tested there.
let package = Package(
    name: "engine",
    platforms: [.macOS(.v14)],
    products: [
        .executable(name: "mindmill-engine", targets: ["mindmill-engine"]),
    ],
    dependencies: [
        .package(path: "../../claude_plugins/kb/core"),
    ],
    targets: [
        .target(name: "EngineHost", dependencies: [
            .product(name: "KBCore", package: "core"),
            .product(name: "KBEngine", package: "core"),
        ]),
        .executableTarget(name: "mindmill-engine", dependencies: ["EngineHost"]),
        .testTarget(name: "EngineHostTests", dependencies: [
            "EngineHost",
            .product(name: "KBCore", package: "core"),
            .product(name: "KBEngine", package: "core"),
        ]),
    ],
    swiftLanguageModes: [.v5]
)
