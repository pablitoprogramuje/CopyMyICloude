import CryptoKit
import Foundation

public enum Paths {
    public static let settings = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("CopyMyICloude", isDirectory: true)
    public static let reports = settings.appendingPathComponent("Raporty", isDirectory: true)

    /// Nazwa bezpieczna także na NAS i dyskach używanych przez Windows.
    public static func safe(_ name: String) -> String {
        let forbidden = CharacterSet(charactersIn: "<>:\"/\\|?*").union(.controlCharacters)
        var result = String(name.unicodeScalars.map { forbidden.contains($0) ? "_" : Character($0) })
        while let last = result.last, last == "." || last == " " { result.removeLast() }
        return result.isEmpty ? "plik" : result
    }

    /// Domyślnie bez rozróżniania wielkości liter, co zaostrza kontrolę rozłączności folderów.
    public static func inside(_ path: URL, _ root: URL, exact: Bool = false) -> Bool {
        let one = path.pathComponents.map { exact ? $0 : $0.lowercased() }
        let two = root.pathComponents.map { exact ? $0 : $0.lowercased() }
        return one.count >= two.count && Array(one.prefix(two.count)) == two
    }

    /// Rozwija łącza także wtedy, gdy końcowe foldery jeszcze nie istnieją.
    static func resolved(_ url: URL) -> URL {
        var base = url.standardizedFileURL
        var rest: [String] = []
        while !FileManager.default.fileExists(atPath: base.path), base.path != "/" {
            rest.insert(base.lastPathComponent, at: 0)
            base.deleteLastPathComponent()
        }
        return rest.reduce(base.resolvingSymlinksInPath()) { $0.appendingPathComponent($1) }
    }

    static func contained(_ folder: URL, _ root: URL) throws {
        guard inside(resolved(folder), root, exact: true) else { throw Failure("Folder docelowy zawiera łącze poza archiwum.") }
    }

    static func separate(_ source: URL?, _ target: URL) throws {
        guard let source else { return }
        let from = resolved(source), to = resolved(target)
        if inside(to, from) || inside(from, to) {
            throw Failure("Źródło i archiwum muszą być rozłączne. Wybierz inny folder.")
        }
    }

    /// Kontroluje i tworzy folder docelowy.
    public static func prepare(source: URL?, destination: URL) throws -> URL {
        guard destination.isFileURL, destination.path.hasPrefix("/") else { throw Failure("Wskaż pełną ścieżkę folderu.") }
        let target = resolved(destination)
        let home = FileManager.default.homeDirectoryForCurrentUser
        if inside(target, resolved(settings)) { throw Failure("Wybierz folder poza ustawieniami i raportami programu.") }
        if inside(target, resolved(home.appendingPathComponent("Library/Mobile Documents"))) {
            throw Failure("Wybierz archiwum poza iCloud Drive.")
        }
        if target.pathComponents.contains(where: { $0.lowercased().hasSuffix(".photoslibrary") }) {
            throw Failure("Nie zapisuj wewnątrz biblioteki Zdjęć.")
        }
        // Bez podłączonego dysku system utworzyłby zwykły folder na dysku Maca.
        let parts = target.pathComponents
        if parts.count > 2, parts[1] == "Volumes", !FileManager.default.fileExists(atPath: "/Volumes/" + parts[2]) {
            throw Failure("Dysk „\(parts[2])” nie jest podłączony.")
        }
        try separate(source, target)
        try FileManager.default.createDirectory(at: target, withIntermediateDirectories: true)
        return target
    }

    static func free(_ folder: URL) -> Int64? {
        let values = try? FileManager.default.attributesOfFileSystem(forPath: folder.path)
        return (values?[.systemFreeSize] as? NSNumber)?.int64Value
    }

    /// Suma SHA-256 z pominięciem pamięci podręcznej, aby sprawdzić dane zapisane na dysku.
    public static func hash(_ file: URL, _ control: Control) throws -> Data {
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        _ = fcntl(handle.fileDescriptor, F_NOCACHE, 1)
        var sum = SHA256()
        while true {
            try control.checkpoint()
            let done = try autoreleasepool { () throws -> Bool in
                guard let data = try handle.read(upToCount: 4 << 20), !data.isEmpty else { return true }
                sum.update(data: data)
                return false
            }
            if done { return Data(sum.finalize()) }
        }
    }
}

/// Cechy pliku z chwili sprawdzenia sumy. Zmiana którejkolwiek unieważnia kontrolę.
struct Stamp: Equatable {
    let number: UInt64, size: UInt64, modified: Date?, created: Date?
    init(_ file: URL) throws {
        let values = try FileManager.default.attributesOfItem(atPath: file.path)
        guard values[.type] as? FileAttributeType == .typeRegular else { throw Failure("\(file.lastPathComponent) nie jest zwykłym plikiem.") }
        number = (values[.systemFileNumber] as? NSNumber)?.uint64Value ?? 0
        size = (values[.size] as? NSNumber)?.uint64Value ?? 0
        modified = values[.modificationDate] as? Date
        created = values[.creationDate] as? Date
    }
}

public extension Data {
    var hex: String { map { String(format: "%02X", $0) }.joined() }
}

/// Suma SHA-256 liczona porcjami.
public struct Checksum {
    private var sum = SHA256()
    public init() {}
    public mutating func add(_ data: Data) { sum.update(data: data) }
    public var value: Data { Data(sum.finalize()) }
}
