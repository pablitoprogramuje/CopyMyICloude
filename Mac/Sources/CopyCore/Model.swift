import Foundation

/// Jeden plik do zapisania, np. zdjęcie albo filmowa część Live Photo.
public struct Part: Sendable, Equatable {
    public let id: String
    public let name: String
    /// Wartość -1 oznacza rozmiar nieznany przed odczytem.
    public let size: Int64
    public let modified: Date?
    public init(id: String, name: String, size: Int64, modified: Date?) {
        self.id = id; self.name = name; self.size = size; self.modified = modified
    }
}

/// Pozycja listy ze wszystkimi częściami. Usuwana jest wyłącznie w całości.
public struct Item: Sendable, Identifiable {
    public let id: String
    public let folder: String
    public let name: String
    public let date: Date?
    public let parts: [Part]
    /// Pozycje jednej rodziny, np. serii zdjęć, wolno usunąć tylko razem.
    public let family: String
    /// Powód bezwarunkowego pozostawienia w źródle.
    public let keep: String?
    public let modified: Date?
    public init(id: String, folder: String, name: String, date: Date?, parts: [Part], family: String? = nil,
                keep: String? = nil, modified: Date? = nil) {
        self.id = id; self.folder = folder; self.name = name; self.date = date; self.parts = parts
        self.family = family ?? id; self.keep = keep; self.modified = modified
    }
    public var size: Int64 { parts.reduce(0) { $0 + max($1.size, 0) } }
}

public struct Failure: LocalizedError {
    public let text: String
    public init(_ text: String) { self.text = text }
    public var errorDescription: String? { text }
}

/// Urządzenie odłączono albo zablokowano. Dalsze kopiowanie nie ma sensu.
public struct SourceLost: LocalizedError {
    public let text: String
    public init(_ text: String) { self.text = text }
    public var errorDescription: String? { text }
}

public protocol Source: AnyObject {
    /// Folder źródłowy, jeśli źródłem jest dysk.
    var root: URL? { get }
    var workers: Int { get }
    /// Czy rozmiar z listy musi dokładnie zgadzać się z odczytem.
    var exactSizes: Bool { get }
    /// Czy usunięcie wielu pozycji wykonać jednym żądaniem. System pyta wtedy tylko raz.
    var batchRemoval: Bool { get }
    func scan(_ control: Control, progress: @escaping (String) -> Void) throws -> [Item]
    func read(_ item: Item, _ part: Part, _ control: Control, consume: @escaping (Data) throws -> Void) throws
    /// Sprawdza tuż przed usunięciem, czy źródło nadal odpowiada kopii.
    func confirm(_ item: Item, hashes: [String: Data], _ control: Control) throws
    /// Wywołuje `verify` bezpośrednio przed wysłaniem każdego żądania, aby jeszcze raz sprawdzić archiwum.
    /// Każdą pozycję, której zniknięcie potwierdzono, zgłasza od razu przez `removed`, także przed późniejszym błędem.
    func remove(_ items: [Item], _ control: Control, verify: () throws -> Void, removed: (String) -> Void) throws
}

/// Pauza i zatrzymanie wspólne dla wszystkich wątków zadania.
public final class Control: @unchecked Sendable {
    private let condition = NSCondition()
    private var pause = false
    private var stop = false
    public init() {}
    public var paused: Bool { condition.lock(); defer { condition.unlock() }; return pause }
    public var cancelled: Bool { condition.lock(); defer { condition.unlock() }; return stop }
    public func setPaused(_ value: Bool) {
        condition.lock(); pause = value; condition.broadcast(); condition.unlock()
    }
    public func cancel() {
        condition.lock(); stop = true; condition.broadcast(); condition.unlock()
    }
    public func checkpoint() throws {
        condition.lock(); defer { condition.unlock() }
        while pause && !stop { condition.wait() }
        if stop { throw CancellationError() }
    }
}
