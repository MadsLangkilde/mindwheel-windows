import EngineHost
import Foundation

let options: HostOptions
do {
    options = try HostOptions.parse(Array(CommandLine.arguments.dropFirst()))
} catch {
    FileHandle.standardError.write(Data("\(error)\n".utf8))
    exit(2)
}

enum Hold {
    @MainActor static var host: EngineHost?
}

MainActor.assumeIsolated {
    let host = EngineHost(options: options)
    do {
        try host.start()
    } catch {
        FileHandle.standardError.write(Data("mindwheel-engine: \(error)\n".utf8))
        exit(1)
    }
    print("mindwheel-engine listening on 127.0.0.1:\(host.port), kb \(host.engine.rootPath), engine.json \(host.fileURL.path)")
    fflush(stdout)
    Hold.host = host
}

// The main run loop, not dispatchMain(): that drains the main queue on worker threads, where the engine's
// main-actor callbacks (file watchers, timers) trap.
while true { RunLoop.main.run() }
