import Foundation
import KBCore
import KBEngine

/// The engine host's command line.
///
///     mindwheel-engine [--kb <knowledge base>] [--parent <pid>] [--port <n>] [--data <folder>] [--plugin <folder>]
///                     [--claude <path>] [--stay] [--phones] [--app-version <version>]
public struct HostOptions {
    /// The knowledge base; default: `KB_ROOT`, else kb's config (`~/.config/kb/config.json`), as the Mac app does.
    public var kb: String?
    /// The shell that started the engine; once it is gone and no desktop client is left, the engine exits unless
    /// it keeps working in the background.
    public var parent: Int32?
    /// The loopback port; 0 takes any free one (the shell reads it from engine.json).
    public var port: UInt16 = 0
    /// The data folder instead of `%APPDATA%\MindWheel` (`MINDWHEEL_DATA`): tests and a second engine on a Mac.
    public var data: String?
    /// The plugin folder (`scripts/kb.py`, skills, hooks); default: Settings, then `plugin` next to the executable.
    public var plugin: String?
    /// The `claude` to run instead of the one found on PATH (`MINDWHEEL_CLAUDE`): tests point it at a stub.
    public var claude: String?
    /// Never exit for being idle (development, the smoke script).
    public var stay = false
    /// Turn phone access on at start.
    public var phones = false
    /// The installed MindWheel's version, which the shell passes for an installed copy: `hello.appVersion`, and what
    /// an update compares with. Nil for a development build.
    public var appVersion: String?
    /// Where the preferences live; tests pass their own.
    public var defaults: UserDefaults = .standard
    /// The command line as given, to start the engine again the same way (`app.restart`, `instance.switch`).
    public var arguments: [String] = []

    public init() {}

    public enum ParseError: Error, CustomStringConvertible {
        case missingValue(String)
        case bad(String, String)
        case unknown(String)

        public var description: String {
            switch self {
            case .missingValue(let f): return "\(f) needs a value."
            case .bad(let f, let v): return "\(f) doesn't take \(v)."
            case .unknown(let f): return "Unknown option \(f). " + HostOptions.usage
            }
        }
    }

    public static let usage = "Usage: mindwheel-engine [--kb <folder>] [--parent <pid>] [--port <n>] [--data <folder>] [--plugin <folder>] [--claude <path>] [--stay] [--phones] [--app-version <version>]"

    public static func parse(_ args: [String]) throws -> HostOptions {
        var o = HostOptions()
        o.arguments = args
        var i = 0
        func value(_ flag: String) throws -> String {
            i += 1
            guard i < args.count else { throw ParseError.missingValue(flag) }
            return args[i]
        }
        while i < args.count {
            let a = args[i]
            switch a {
            case "--kb", "--root": o.kb = try value(a)
            case "--parent":
                let v = try value(a)
                guard let pid = Int32(v) else { throw ParseError.bad(a, v) }
                o.parent = pid
            case "--port":
                let v = try value(a)
                guard let p = UInt16(v) else { throw ParseError.bad(a, v) }
                o.port = p
            case "--data": o.data = try value(a)
            case "--plugin": o.plugin = try value(a)
            case "--claude": o.claude = try value(a)
            case "--stay": o.stay = true
            case "--phones": o.phones = true
            case "--app-version":
                let v = try value(a).trimmingCharacters(in: .whitespaces)
                o.appVersion = v.isEmpty ? nil : v
            default: throw ParseError.unknown(a)
            }
            i += 1
        }
        return o
    }

    /// The knowledge base to start on.
    public func root(environment: [String: String] = ProcessInfo.processInfo.environment) -> (path: String, override: Bool) {
        if let kb, !kb.isEmpty { return (kb, true) }
        return MindWheelEngine.startRoot(arguments: [], environment: environment)
    }

    /// The command line for starting the engine again on `root` (another instance); nil keeps the knowledge base.
    public func restartArguments(root: String? = nil) -> [String] {
        guard let root else { return arguments }
        var out: [String] = []
        var i = 0
        while i < arguments.count {
            if arguments[i] == "--kb" || arguments[i] == "--root" {
                i += 2
                continue
            }
            out.append(arguments[i])
            i += 1
        }
        return kb == nil ? out : out + ["--kb", root]
    }

    /// The plugin folder: `--plugin`, else the one chosen in Settings, else `plugin` next to the executable, else a
    /// development checkout.
    public func pluginRoot() -> String {
        if let plugin, !plugin.isEmpty { return plugin }
        let exe = URL(fileURLWithPath: CommandLine.arguments.first ?? "").resolvingSymlinksInPath()
        let bundled = exe.deletingLastPathComponent().appendingPathComponent("plugin").path
        return PluginLocation.resolve(chosen: defaults.string(forKey: "pluginRoot"), bundled: bundled).path
    }
}
