import CryptoKit
import Foundation

/// Zwykły folder albo iCloud Drive. Usunięte pliki trafiają do Kosza.
public final class FolderSource: Source {
    public let root: URL?
    public let workers = 3
    public let exactSizes = true
    public let batchRemoval = false
    private let folder: URL
    private let lock = NSLock()
    private var checked: [String: Stamp] = [:]

    public init(_ folder: URL) { self.folder = folder.resolvingSymlinksInPath(); root = self.folder }

    public func scan(_ control: Control, progress: @escaping (String) -> Void) throws -> [Item] {
        let keys: Set<URLResourceKey> = [.isRegularFileKey, .fileSizeKey, .contentModificationDateKey]
        var failure: Error?
        guard !folder.pathComponents.contains(where: { $0.lowercased().hasSuffix(".photoslibrary") }) else {
            throw Failure("Bibliotekę Zdjęć obsługuje źródło „Zdjęcia i iCloud”.")
        }
        // Pakiety, np. biblioteka Zdjęć, są całością. Usunięcie ich części zniszczyłoby zawartość.
        guard let list = FileManager.default.enumerator(at: folder, includingPropertiesForKeys: Array(keys), options: [.skipsPackageDescendants], errorHandler: { _, error in
            failure = error
            return false
        }) else { throw Failure("Nie można odczytać folderu.") }
        var result: [Item] = []
        let depth = folder.pathComponents.count
        for case let url as URL in list {
            try control.checkpoint()
            let values = try url.resourceValues(forKeys: keys)
            guard values.isRegularFile == true, url.lastPathComponent != ".DS_Store" else { continue }
            let parts = url.pathComponents.dropFirst(depth)
            let path = parts.joined(separator: "/")
            let size = Int64(values.fileSize ?? -1)
            result.append(Item(id: path, folder: parts.dropLast().joined(separator: "/"), name: url.lastPathComponent,
                               date: values.contentModificationDate,
                               parts: [Part(id: path, name: url.lastPathComponent, size: size, modified: values.contentModificationDate)],
                               keep: size > 0 ? nil : "Pusty plik lub nieznany rozmiar.", modified: values.contentModificationDate))
            if result.count % 500 == 0 { progress("Znaleziono \(result.count)") }
        }
        if let failure { throw failure }
        return result
    }

    public func read(_ item: Item, _ part: Part, _ control: Control, consume: @escaping (Data) throws -> Void) throws {
        let handle = try FileHandle(forReadingFrom: try location(item))
        defer { try? handle.close() }
        while true {
            try control.checkpoint()
            let done = try autoreleasepool { () throws -> Bool in
                guard let data = try handle.read(upToCount: 1 << 20), !data.isEmpty else { return true }
                try consume(data)
                return false
            }
            if done { break }
        }
        // Suma potwierdza tylko lokalne bajty, a nowsza wersja może czekać w iCloud.
        try current(item)
    }

    /// Podfolder mógł zostać zastąpiony łączem, np. do archiwum.
    private func location(_ item: Item) throws -> URL {
        let file = folder.appendingPathComponent(item.id)
        try Paths.contained(file.deletingLastPathComponent(), folder)
        let real = file.deletingLastPathComponent().resolvingSymlinksInPath().pathComponents
        guard real == file.deletingLastPathComponent().pathComponents else { throw Failure("Folder źródłowy zawiera łącze.") }
        _ = try Stamp(file)
        return file
    }

    public func confirm(_ item: Item, hashes: [String: Data], _ control: Control) throws {
        try current(item)
        let file = try location(item), before = try Stamp(file)
        guard try Paths.hash(file, control) == hashes[item.id], try Stamp(file) == before else {
            throw Failure("Źródło zmieniło się po zapisie kopii.")
        }
        lock.withLock { checked[item.id] = before }
    }

    /// Lokalna kopia z iCloud Drive może być starsza niż plik w chmurze.
    private func current(_ item: Item) throws {
        var url = folder.appendingPathComponent(item.id)
        url.removeAllCachedResourceValues()
        let values = try url.resourceValues(forKeys: [.isUbiquitousItemKey, .ubiquitousItemDownloadingStatusKey])
        if values.isUbiquitousItem == true, values.ubiquitousItemDownloadingStatus != .current {
            throw Failure("Plik w iCloud Drive nie ma najnowszej wersji na tym Macu. Pobierz go w Finderze i odczytaj listę ponownie.")
        }
    }

    public func remove(_ items: [Item], _ control: Control, verify: () throws -> Void, removed: (String) -> Void) throws {
        for item in items {
            try verify()
            // Koordynacja wstrzymuje zapis przez iCloud i inne programy na czas ostatniej kontroli i usunięcia.
            var problem: NSError?
            var failure: Error?
            NSFileCoordinator().coordinate(writingItemAt: try location(item), options: .forDeleting, error: &problem) { file in
                do {
                    try current(item)
                    guard file.path == (try location(item)).path, try Stamp(file) == lock.withLock({ checked[item.id] }) else {
                        throw Failure("Źródło zmieniło się po sprawdzeniu.")
                    }
                    try FileManager.default.trashItem(at: file, resultingItemURL: nil)
                } catch { failure = error }
            }
            if let error = failure ?? problem { throw error }
            removed(item.id)
        }
    }
}
