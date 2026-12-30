// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "CopyMyICloude",
    platforms: [.macOS(.v14)],
    targets: [
        .target(name: "CopyCore"),
        .executableTarget(name: "CopyMyICloude", dependencies: ["CopyCore"]),
        // Zwykly program zamiast XCTest, aby wystarczyly narzedzia wiersza polecen Xcode.
        .executableTarget(name: "Testy", dependencies: ["CopyCore"])
    ]
)
