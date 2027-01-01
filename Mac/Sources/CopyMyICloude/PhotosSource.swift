import CopyCore
import Foundation
import Photos

/// Biblioteka Zdjęć na Macu. System pobiera z iCloud prawdziwe oryginały, także filmy Live Photo i RAW.
final class PhotosSource: Source {
    let root: URL? = nil
    let workers = 3
    let exactSizes = false
    let batchRemoval = true
    private static let silence: TimeInterval = 180

    func scan(_ control: Control, progress: @escaping (String) -> Void) throws -> [Item] {
        let answer = DispatchSemaphore(value: 0)
        PHPhotoLibrary.requestAuthorization(for: .readWrite) { _ in answer.signal() }
        answer.wait()
        guard PHPhotoLibrary.authorizationStatus(for: .readWrite) == .authorized else {
            throw Failure("Brak pełnego dostępu do Zdjęć. Włącz go w Ustawieniach systemowych: Prywatność i ochrona → Zdjęcia.")
        }
        let options = PHFetchOptions()
        options.includeAssetSourceTypes = [.typeUserLibrary]
        // Ukryte elementy serii też muszą być widoczne, bo decydują o możliwości usunięcia całości.
        options.includeAllBurstAssets = true
        options.sortDescriptors = [NSSortDescriptor(key: "creationDate", ascending: false)]
        let assets = PHAsset.fetchAssets(with: options)
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.dateFormat = "yyyy-MM"
        var result: [Item] = []
        result.reserveCapacity(assets.count)
        for index in 0..<assets.count {
            try control.checkpoint()
            autoreleasepool {
                let asset = assets.object(at: index)
                result.append(Self.item(asset, folder: asset.creationDate.map(format.string) ?? "Bez daty"))
            }
            if index % 100 == 0 { progress("Odczytano \(index) z \(assets.count)") }
        }
        return result
    }

    private static func identifier(_ resource: PHAssetResource) -> String {
        "\(resource.type.rawValue)|\(resource.originalFilename)"
    }

    private static func item(_ asset: PHAsset, folder: String) -> Item {
        let resources = PHAssetResource.assetResources(for: asset)
        let primary = resources.first { [.photo, .video, .audio].contains($0.type) }
        let name = primary?.originalFilename ?? resources.first?.originalFilename ?? "Bez nazwy"
        let stem = (name as NSString).deletingPathExtension
        let parts = resources.map { resource -> Part in
            let ending = (resource.originalFilename as NSString).pathExtension
            let file: String
            switch resource.type {
            case .photo, .video, .audio, .pairedVideo, .alternatePhoto: file = resource.originalFilename
            case .fullSizePhoto, .fullSizeVideo, .fullSizePairedVideo: file = "\(stem) (edycja).\(ending)"
            case .adjustmentData: file = "\(stem) (edycja).\(ending.isEmpty ? "plist" : ending)"
            default: file = "\(stem) (część \(resource.type.rawValue)).\(ending)"
            }
            // Rozmiar służy tylko do wyświetlania i oceny miejsca. O zgodności decyduje suma SHA-256.
            let size = resource.responds(to: NSSelectorFromString("fileSize"))
                ? (resource.value(forKey: "fileSize") as? NSNumber)?.int64Value ?? -1 : -1
            return Part(id: identifier(resource), name: file, size: size, modified: asset.creationDate)
        }
        let unique = Set(parts.map(\.id)).count == parts.count
        let keep = primary == nil ? "Biblioteka nie udostępnia oryginału."
            : !unique ? "Niejednoznaczny zestaw plików." : nil
        return Item(id: asset.localIdentifier, folder: folder, name: name, date: asset.creationDate, parts: parts,
                    family: asset.burstIdentifier.map { "seria|" + $0 }, keep: keep, modified: asset.modificationDate)
    }

    private func asset(_ item: Item) throws -> PHAsset {
        let options = PHFetchOptions()
        options.includeAllBurstAssets = true
        guard let asset = PHAsset.fetchAssets(withLocalIdentifiers: [item.id], options: options).firstObject else {
            throw Failure("Pozycji nie ma już w bibliotece Zdjęć.")
        }
        return asset
    }

    /// Stan jednego pobierania. Zakończone nie przyjmuje spóźnionych danych.
    private final class Download: @unchecked Sendable {
        let state = NSLock(), consuming = NSLock(), done = DispatchSemaphore(value: 0)
        private var last = Date(), busy = false, closed = false, failure: Error?
        func touch() { state.withLock { last = Date() } }
        var idle: TimeInterval { state.withLock { busy ? 0 : Date().timeIntervalSince(last) } }
        var error: Error? { state.withLock { failure } }
        func close() { state.withLock { closed = true }; consuming.withLock { } }
        func receive(_ body: () throws -> Void) {
            consuming.withLock {
                guard state.withLock({ () -> Bool in
                    if closed || failure != nil { return false }
                    busy = true
                    return true
                }) else { return }
                var problem: Error?
                do { try body() } catch { problem = error }
                state.withLock { busy = false; last = Date(); if let problem { failure = problem } }
            }
        }
        func finish(_ error: Error?) {
            state.withLock { if failure == nil { failure = error } }
            done.signal()
        }
    }

    func read(_ item: Item, _ part: Part, _ control: Control, consume: @escaping (Data) throws -> Void) throws {
        let matching = PHAssetResource.assetResources(for: try asset(item)).filter { Self.identifier($0) == part.id }
        guard let resource = matching.first else {
            throw Failure("Biblioteka nie udostępnia już pliku \(part.name). Odczytaj listę ponownie.")
        }
        guard matching.count == 1 else { throw Failure("Pozycja ma kilka plików o nazwie \(part.name). Nie można ich rozróżnić.") }
        let download = Download()
        let options = PHAssetResourceRequestOptions()
        options.isNetworkAccessAllowed = true
        options.progressHandler = { _ in download.touch() }
        let request = PHAssetResourceManager.default().requestData(for: resource, options: options) { data in
            download.receive { try consume(data) }
        } completionHandler: { download.finish($0) }
        func abandon() {
            PHAssetResourceManager.default().cancelDataRequest(request)
            download.close()
        }
        while download.done.wait(timeout: .now() + 0.5) == .timedOut {
            if control.cancelled { abandon(); throw CancellationError() }
            if let error = download.error { abandon(); throw error }
            if !control.paused, download.idle > Self.silence {
                abandon()
                throw Failure("iCloud nie odpowiada od 3 minut. Spróbuj ponownie później.")
            }
        }
        download.close()
        if let error = download.error { throw error }
    }

    func confirm(_ item: Item, hashes: [String: Data], _ control: Control) throws {
        let asset = try asset(item)
        let now = PHAssetResource.assetResources(for: asset).map(Self.identifier).sorted()
        guard asset.modificationDate == item.modified, now == item.parts.map(\.id).sorted() else {
            throw Failure("Pozycja zmieniła się w bibliotece po odczytaniu listy.")
        }
        guard asset.canPerform(.delete) else { throw Failure("System nie pozwala usunąć tej pozycji.") }
    }

    func remove(_ items: [Item], _ control: Control, verify: () throws -> Void, removed: (String) -> Void) throws {
        // Wcześniej sprawdzone zdjęcie mogło zostać w międzyczasie zmienione, a kontrola całej partii trwa długo.
        for item in items {
            try control.checkpoint()
            try autoreleasepool { try confirm(item, hashes: [:], control) }
        }
        try verify()
        let identifiers = items.map(\.id)
        let options = PHFetchOptions()
        options.includeAllBurstAssets = true
        do {
            // System sam pokazuje pytanie o zgodę i przenosi pozycje do „Ostatnio usunięte”.
            try PHPhotoLibrary.shared().performChangesAndWait {
                PHAssetChangeRequest.deleteAssets(PHAsset.fetchAssets(withLocalIdentifiers: identifiers, options: options))
            }
        } catch let error as PHPhotosError where error.code == .userCancelled {
            throw Failure("Nie potwierdzono usuwania w oknie systemu. Nic nie usunięto.")
        }
        var left: Set<String> = []
        PHAsset.fetchAssets(withLocalIdentifiers: identifiers, options: options).enumerateObjects { asset, _, _ in
            left.insert(asset.localIdentifier)
        }
        Set(identifiers).subtracting(left).forEach(removed)
    }
}
