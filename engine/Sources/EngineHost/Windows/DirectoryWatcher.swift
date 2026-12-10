#if os(Windows)
import Foundation
import KBCore
import WinSDK

/// Watches a folder tree with `ReadDirectoryChangesW` and reports the changed paths once things have been quiet for
/// `debounce` seconds; paths inside `.git` are left out. The host makes it the engine's watcher with
/// `FileWatchers.factory`.
public final class DirectoryChangesWatcher: FileWatching, @unchecked Sendable {
    private let path: String
    private let debounce: TimeInterval
    private let queue: DispatchQueue
    private let handler: ([String]) -> Void
    private let lock = NSLock()
    private var handle: HANDLE?
    private var pending: Set<String> = []
    private var flush: DispatchWorkItem?
    private var stopped = false

    public init(path: String, debounce: TimeInterval = 0.2, callbackQueue: DispatchQueue = .main, handler: @escaping ([String]) -> Void) {
        self.path = path
        self.debounce = debounce
        self.queue = callbackQueue
        self.handler = handler
    }

    @discardableResult
    public func start() -> Bool {
        let h = path.withCString(encodedAs: UTF16.self) {
            CreateFileW($0, DWORD(FILE_LIST_DIRECTORY), DWORD(FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE),
                        nil, DWORD(OPEN_EXISTING), DWORD(FILE_FLAG_BACKUP_SEMANTICS), nil)
        }
        guard let h, h != INVALID_HANDLE_VALUE else { return false }
        lock.withLock { handle = h }
        let thread = Thread { [weak self] in self?.run(h) }
        thread.name = "DirectoryChangesWatcher"
        thread.start()
        return true
    }

    private func run(_ h: HANDLE) {
        let size = 64 * 1024
        let buffer = UnsafeMutableRawPointer.allocate(byteCount: size, alignment: 8)
        defer { buffer.deallocate() }
        let filter = DWORD(FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_DIR_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE
                           | FILE_NOTIFY_CHANGE_SIZE | FILE_NOTIFY_CHANGE_CREATION)
        while true {
            var returned: DWORD = 0
            let ok = ReadDirectoryChangesW(h, buffer, DWORD(size), true, filter, &returned, nil, nil)
            if lock.withLock({ stopped }) { return }
            guard ok else { return }
            var changed: [String] = []
            if returned == 0 {
                changed.append(path)
            } else {
                var offset = 0
                while true {
                    let info = buffer.advanced(by: offset).assumingMemoryBound(to: FILE_NOTIFY_INFORMATION.self)
                    let chars = Int(info.pointee.FileNameLength) / MemoryLayout<WCHAR>.size
                    let name = withUnsafePointer(to: &info.pointee.FileName) {
                        $0.withMemoryRebound(to: WCHAR.self, capacity: chars) {
                            String(decoding: UnsafeBufferPointer(start: $0, count: chars), as: UTF16.self)
                        }
                    }
                    changed.append(path + "\\" + name)
                    guard info.pointee.NextEntryOffset != 0 else { break }
                    offset += Int(info.pointee.NextEntryOffset)
                }
            }
            report(changed.filter { !FileWatchers.isInsideGit($0) })
        }
    }

    private func report(_ paths: [String]) {
        guard !paths.isEmpty else { return }
        lock.lock()
        pending.formUnion(paths)
        flush?.cancel()
        let item = DispatchWorkItem { [weak self] in
            guard let self else { return }
            let batch = self.lock.withLock { () -> [String] in
                defer { self.pending = [] }
                return self.stopped ? [] : Array(self.pending).sorted()
            }
            if !batch.isEmpty { self.handler(batch) }
        }
        flush = item
        lock.unlock()
        queue.asyncAfter(deadline: .now() + debounce, execute: item)
    }

    public func stop() {
        let h = lock.withLock { () -> HANDLE? in
            stopped = true
            flush?.cancel()
            defer { handle = nil }
            return handle
        }
        guard let h else { return }
        _ = CancelIoEx(h, nil)
        CloseHandle(h)
    }

    deinit { stop() }
}
#endif
