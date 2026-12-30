import CryptoKit
import Foundation

public enum CopyState: String, Sendable {
    case waiting = "Oczekuje", reading = "Kopiowanie", copied = "Skopiowano", existing = "Już jest"
    case failed = "Błąd", removed = "Usunięto", kept = "Zachowano"
}

public struct Snapshot: Sendable {
    public var completed = 0, errors = 0, removed = 0, kept = 0
    public var processed: Int64 = 0, written: Int64 = 0, removedBytes: Int64 = 0
    public var current = ""
    public var states: [String: CopyState] = [:]
    public var details: [String: String] = [:]
}

public struct Receipt: Sendable {
    public let part: Part
    public let file: URL
    public let hash: Data
    public let size: Int64
    public let existing: Bool
}

/// Kopiuje przez plik tymczasowy, sprawdza zapis i dopiero wtedy nadaje nazwę.
/// Usuwa wyłącznie pozycje, których wszystkie części mają sprawdzoną kopię.
public final class Transfer: @unchecked Sendable {
    public let report: URL
    public let items: [Item]
    private let source: Source
    private let destination: URL
    private let catalog: [Item]
    private let control: Control
    private let lock = NSLock()
    private let placing = NSLock()
    private var status = Snapshot()
    private var receipts: [String: [Receipt]] = [:]
    private var next = 0
    private var fatal: Error?
    private var log: FileHandle?
    private var finished = false

    public init(source: Source, destination: URL, items: [Item], catalog: [Item], control: Control, reports: URL = Paths.reports) {
        self.source = source; self.destination = destination; self.items = items; self.catalog = catalog; self.control = control
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.dateFormat = "yyyyMMdd-HHmmss"
        report = reports.appendingPathComponent("\(format.string(from: Date()))-\(UUID().uuidString).jsonl")
    }

    public var snapshot: Snapshot { locked { status } }
    public func receipts(for id: String) -> [Receipt] { locked { receipts[id] ?? [] } }

    private func locked<T>(_ body: () throws -> T) rethrows -> T {
        lock.lock(); defer { lock.unlock() }
        return try body()
    }

    // MARK: Kopiowanie

    public func copy() throws {
        let root = try Paths.prepare(source: source.root, destination: destination)
        if let free = Paths.free(root) {
            let needed = items.reduce(Int64(0)) { sum, item in
                sum + item.parts.reduce(0) { $0 + (FileManager.default.fileExists(atPath: target(root, item, $1).path) ? 0 : max($1.size, 0)) }
            }
            if needed > free {
                throw Failure("Brakuje ok. \(ByteCountFormatter.string(fromByteCount: needed - free, countStyle: .file)) miejsca. Zmniejsz zaznaczenie lub zmień dysk.")
            }
        }
        try openLog()
        defer { closeLog() }
        DispatchQueue.concurrentPerform(iterations: max(1, min(source.workers, 6))) { _ in
            while let item = take() { copy(item, root) }
        }
        if let error = locked({ fatal }) { throw error }
        try control.checkpoint()
        locked { finished = true }
    }

    private func take() -> Item? {
        locked {
            guard fatal == nil, next < items.count else { return nil }
            defer { next += 1 }
            return items[next]
        }
    }

    private func copy(_ item: Item, _ root: URL) {
        do {
            try control.checkpoint()
            set(item, .reading)
            var done: [Receipt] = []
            for part in item.parts { done.append(try copy(item, part, root)) }
            if done.isEmpty { throw Failure("Źródło nie udostępnia żadnego pliku tej pozycji.") }
            for receipt in done { try write(item, receipt.existing ? .existing : .copied, receipt) }
            let state: CopyState = done.allSatisfy(\.existing) ? .existing : .copied
            locked {
                receipts[item.id] = done
                status.completed += 1
                status.states[item.id] = state
                status.details[item.id] = done.first?.file.path
            }
        } catch is CancellationError {
            locked { status.states[item.id] = .waiting; fatal = fatal ?? CancellationError() }
        } catch {
            locked {
                status.completed += 1
                status.errors += 1
                status.states[item.id] = .failed
                status.details[item.id] = error.localizedDescription
                if error is SourceLost { fatal = fatal ?? error }
            }
            do { try write(item, .failed, nil, error: error.localizedDescription) }
            catch { locked { fatal = fatal ?? error } }
        }
    }

    private func target(_ root: URL, _ item: Item, _ part: Part) -> URL {
        item.folder.split(separator: "/").reduce(root) { $0.appendingPathComponent(Paths.safe(String($1)), isDirectory: true) }
            .appendingPathComponent(Paths.safe(part.name))
    }

    private func copy(_ item: Item, _ part: Part, _ root: URL) throws -> Receipt {
        let files = FileManager.default
        let wanted = target(root, item, part)
        let folder = wanted.deletingLastPathComponent()
        // Kontrola przed utworzeniem folderu, aby łącze w archiwum nie przeniosło zapisu w inne miejsce.
        try Paths.contained(folder, root)
        try files.createDirectory(at: folder, withIntermediateDirectories: true)
        try Paths.contained(folder, root)
        locked { status.current = part.name }

        let temp = folder.appendingPathComponent(".cmic-\(UUID().uuidString).partial")
        guard files.createFile(atPath: temp.path, contents: nil) else { throw Failure("Nie można zapisać w folderze docelowym.") }
        var owned = true
        defer { if owned { try? files.removeItem(at: temp) } }
        let output = try FileHandle(forWritingTo: temp)
        var sum = SHA256()
        var count: Int64 = 0
        do {
            defer { try? output.close() }
            try source.read(item, part, control) { [self] data in
                try control.checkpoint()
                try output.write(contentsOf: data)
                sum.update(data: data)
                count += Int64(data.count)
                locked { status.written += Int64(data.count); status.processed += Int64(data.count) }
            }
            try output.synchronize()
        }
        if count == 0 { throw Failure("Źródło zwróciło pusty plik \(part.name).") }
        if source.exactSizes, part.size >= 0, count != part.size {
            throw Failure("Rozmiar danych \(part.name) nie zgadza się z listą.")
        }
        let digest = Data(sum.finalize())
        if let modified = part.modified { try? files.setAttributes([.modificationDate: modified], ofItemAtPath: temp.path) }
        guard try Paths.hash(temp, control) == digest else { throw Failure("Kopia ma inną sumę SHA-256.") }

        // Zajęta nazwa: zgodną kopię zostawiamy, a inną treść zapisujemy z fragmentem sumy.
        let stem = wanted.deletingPathExtension().lastPathComponent, ending = wanted.pathExtension
        let other = folder.appendingPathComponent("\(stem) (\(digest.hex.prefix(12)))" + (ending.isEmpty ? "" : "." + ending))
        for file in [wanted, other] {
            let placed = try placing.withLock { () throws -> Bool in
                try Paths.contained(folder, root)
                if (try? files.attributesOfItem(atPath: file.path)) != nil { return false }
                try files.moveItem(at: temp, to: file)
                owned = false
                return true
            }
            if placed { return Receipt(part: part, file: file, hash: digest, size: count, existing: false) }
            if try matches(file, count, digest) { return Receipt(part: part, file: file, hash: digest, size: count, existing: true) }
        }
        throw Failure("Obie nazwy są zajęte przez różne pliki. Wybierz inny folder.")
    }

    private func matches(_ file: URL, _ size: Int64, _ hash: Data) throws -> Bool {
        let values = try FileManager.default.attributesOfItem(atPath: file.path)
        guard values[.type] as? FileAttributeType == .typeRegular, (values[.size] as? NSNumber)?.int64Value == size else { return false }
        return try Paths.hash(file, control) == hash
    }

    // MARK: Usuwanie

    /// Rodziny, w których każda pozycja z pełnej listy została wybrana i w całości skopiowana.
    private func families() -> [[Item]] {
        let copied = locked { receipts }
        let removed = locked { status.states.filter { $0.value == .removed } }
        let all = Dictionary(grouping: catalog, by: \.family)
        return Dictionary(grouping: items, by: \.family).values.filter { group in
            let members = all[group[0].family] ?? []
            return members.count == group.count && group.allSatisfy {
                $0.keep == nil && removed[$0.id] == nil && !$0.parts.isEmpty && copied[$0.id]?.count == $0.parts.count
            }
        }.sorted { $0[0].id < $1[0].id }
    }

    public func removable() -> [Item] { locked({ finished }) ? families().flatMap { $0 } : [] }

    public func clean() throws {
        guard locked({ finished }) else { throw Failure("Usuwanie wymaga zakończonego kopiowania.") }
        try openLog()
        defer { closeLog() }
        let groups = families()
        let allowed = Set(groups.joined().map(\.id))
        for item in items where !allowed.contains(item.id) {
            guard locked({ status.states[item.id] == .copied || status.states[item.id] == .existing }) else { continue }
            try keep(item, item.keep ?? "Niepełny zestaw. Pozostawiono w źródle.")
        }
        var waiting: [Item] = []
        for group in groups {
            for item in group {
                try control.checkpoint()
                locked { status.current = item.name }
                do { try check(item) }
                catch is CancellationError { throw CancellationError() }
                catch {
                    // Pierwsza niezgodność zatrzymuje usuwanie. Przy jednym wspólnym żądaniu nie usunięto jeszcze niczego.
                    try keep(item, error.localizedDescription)
                    throw Failure("Przerwano usuwanie. \(item.name): \(error.localizedDescription)")
                }
            }
            if source.batchRemoval { waiting += group } else { try remove(group) }
        }
        if !waiting.isEmpty { try remove(waiting) }
    }

    private func check(_ item: Item) throws {
        let copies = receipts(for: item.id)
        for copy in copies {
            guard try matches(copy.file, copy.size, copy.hash) else { throw Failure("Plik w archiwum zmienił się.") }
        }
        try source.confirm(item, hashes: Dictionary(copies.map { ($0.part.id, $0.hash) }, uniquingKeysWith: { one, _ in one }), control)
    }

    private func remove(_ group: [Item]) throws {
        try control.checkpoint()
        // Archiwum mogło zniknąć podczas długiej kontroli, np. po odłączeniu NAS.
        for item in group {
            for copy in receipts(for: item.id) where !FileManager.default.fileExists(atPath: copy.file.path) {
                throw Failure("Archiwum jest niedostępne. Niczego więcej nie usunięto.")
            }
        }
        let gone = try source.remove(group, control)
        var left = 0
        for item in group {
            if gone.contains(item.id) {
                locked { status.states[item.id] = .removed; status.removed += 1; status.removedBytes += item.size }
                for copy in receipts(for: item.id) { try write(item, .removed, copy) }
            } else {
                left += 1
                try keep(item, "Źródło nie potwierdziło usunięcia.")
            }
        }
        if left > 0 { throw Failure("Źródło nie potwierdziło usunięcia \(left) pozycji. Przerwano usuwanie.") }
    }

    private func keep(_ item: Item, _ reason: String) throws {
        locked { status.states[item.id] = .kept; status.kept += 1; status.details[item.id] = reason }
        try write(item, .kept, nil, note: reason)
    }

    // MARK: Raport

    private struct Line: Encodable {
        let Time: String, File: String, Status: String
        let Target: String?, Sha256: String?, Error: String?, Note: String?
    }

    private func openLog() throws {
        let files = FileManager.default
        try files.createDirectory(at: report.deletingLastPathComponent(), withIntermediateDirectories: true)
        if !files.fileExists(atPath: report.path), !files.createFile(atPath: report.path, contents: nil) {
            throw Failure("Nie można utworzyć raportu.")
        }
        let handle = try FileHandle(forWritingTo: report)
        try handle.seekToEnd()
        locked { log = handle }
    }

    private func closeLog() { locked { try? log?.close(); log = nil } }

    private func set(_ item: Item, _ state: CopyState) { locked { status.states[item.id] = state } }

    private func write(_ item: Item, _ state: CopyState, _ receipt: Receipt?, error: String? = nil, note: String? = nil) throws {
        let name = item.folder.isEmpty ? receipt?.part.name ?? item.name : item.folder + "/" + (receipt?.part.name ?? item.name)
        let line = Line(Time: ISO8601DateFormatter().string(from: Date()), File: name, Status: state.rawValue,
                        Target: receipt?.file.path, Sha256: receipt?.hash.hex, Error: error, Note: note)
        var data = try JSONEncoder().encode(line)
        data.append(10)
        try locked { try log?.write(contentsOf: data) }
    }
}
