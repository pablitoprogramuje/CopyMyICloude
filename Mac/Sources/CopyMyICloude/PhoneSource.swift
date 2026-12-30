import CopyCore
import Foundation
import ImageCaptureCore

/// iPhone podłączony kablem. Pliki czytamy bez konwersji do zgodnych formatów.
final class PhoneSource: NSObject, Source, ICDeviceBrowserDelegate, ICCameraDeviceDelegate {
    let root: URL? = nil
    // Jeden strumień na urządzenie.
    let workers = 1
    let exactSizes = true
    let batchRemoval = false
    private static let block: Int64 = 4 << 20

    private let browser = ICDeviceBrowser()
    private let lock = NSLock()
    private var device: ICCameraDevice?
    private var files: [String: ICCameraFile] = [:]
    private var ready = false
    private var lost = false
    private var restricted = false
    /// Zestawy zmienione na telefonie po odczytaniu listy.
    private var altered: Set<String> = []
    private var problem: String?

    private func locked<T>(_ body: () throws -> T) rethrows -> T { lock.lock(); defer { lock.unlock() }; return try body() }

    func scan(_ control: Control, progress: @escaping (String) -> Void) throws -> [Item] {
        progress("Szukam iPhone’a")
        DispatchQueue.main.sync {
            browser.delegate = self
            browser.browsedDeviceTypeMask = ICDeviceTypeMask(rawValue:
                ICDeviceTypeMask.camera.rawValue | ICDeviceLocationTypeMask.local.rawValue) ?? .camera
            browser.start()
        }
        try wait(control, 20, "Nie znaleziono iPhone’a. Podłącz go kablem, odblokuj i wybierz „Ufaj”.") { self.device != nil }
        var tick = 0
        try wait(control, 600, "iPhone nie przekazał listy plików. Odblokuj go i spróbuj ponownie.") {
            tick += 1
            if tick % 5 == 0, let device = self.device { progress("Odczyt listy z iPhone’a: \(device.contentCatalogPercentCompleted)%") }
            return self.ready
        }
        guard let device = locked({ device }) else { throw SourceLost("Utracono połączenie z iPhone’em.") }

        var found: [String: ICCameraFile] = [:]
        var groups: [String: [ICCameraFile]] = [:]
        var order: [String] = []
        func add(_ item: ICCameraItem) {
            guard let file = item as? ICCameraFile, let name = file.name else { return }
            let folder = file.parentFolder?.name ?? "iPhone"
            let key = "\(folder)/\(name)|\(file.ptpObjectHandle)"
            guard found[key] == nil else { return }
            found[key] = file
            let family = folder + "/" + Self.stem(name)
            if groups[family] == nil { order.append(family) }
            groups[family, default: []].append(file)
            file.sidecarFiles?.forEach(add)
            if let raw = file.pairedRawImage { add(raw) }
        }
        device.mediaFiles?.forEach(add)
        locked { files = found }
        return order.map { family in
            let group = groups[family]!
            let parts = group.map { file in
                Part(id: "\(file.parentFolder?.name ?? "iPhone")/\(file.name!)|\(file.ptpObjectHandle)", name: file.name!,
                     size: Int64(file.fileSize), modified: file.fileModificationDate ?? file.modificationDate)
            }
            let first = group.first { !$0.name!.uppercased().hasSuffix(".AAE") } ?? group[0]
            let burst = group.compactMap(\.burstUUID).first { !$0.isEmpty }
            return Item(id: family, folder: first.parentFolder?.name ?? "iPhone", name: first.name!,
                        date: first.fileCreationDate ?? first.creationDate, parts: parts,
                        family: burst.map { "seria|" + $0 },
                        keep: parts.contains { $0.size <= 0 } ? "Pusty plik lub nieznany rozmiar." : nil)
        }
    }

    /// Zdjęcie, film Live Photo, edycja IMG_E i plik AAE należą do jednej pozycji.
    private static func stem(_ name: String) -> String {
        let stem = (name as NSString).deletingPathExtension.uppercased()
        return stem.hasPrefix("IMG_E") ? "IMG_" + stem.dropFirst(5) : stem
    }

    private func wait(_ control: Control, _ seconds: TimeInterval, _ message: String, _ condition: () -> Bool) throws {
        let end = Date().addingTimeInterval(seconds)
        while !locked(condition) {
            if control.cancelled { throw CancellationError() }
            if let problem = locked({ problem }) { throw Failure(problem) }
            if locked({ lost }) { throw SourceLost("Utracono połączenie z iPhone’em.") }
            if Date() > end { throw Failure(message) }
            Thread.sleep(forTimeInterval: 0.2)
        }
    }

    private func connected() throws {
        let (gone, closed) = locked { (lost, restricted) }
        if gone { throw SourceLost("Utracono połączenie z iPhone’em. Podłącz go i wznów do tego samego folderu.") }
        if closed { throw SourceLost("iPhone jest zablokowany. Odblokuj go, odczytaj listę i wznów do tego samego folderu.") }
    }

    private final class Box<T>: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: T?
        var value: T? { get { lock.withLock { stored } } set { lock.withLock { stored = newValue } } }
    }

    func read(_ item: Item, _ part: Part, _ control: Control, consume: @escaping (Data) throws -> Void) throws {
        guard let file = locked({ files[part.id] }) else { throw Failure("Pliku nie ma już na liście. Odczytaj ją ponownie.") }
        var offset: Int64 = 0
        while offset < part.size {
            try control.checkpoint()
            try connected()
            let count = min(Self.block, part.size - offset), start = offset
            let answer = Box<Result<Data, Error>>(), done = DispatchSemaphore(value: 0)
            DispatchQueue.main.async {
                file.requestReadData(atOffset: off_t(start), length: off_t(count)) { data, error in
                    if let data, !data.isEmpty { answer.value = .success(data) }
                    else { answer.value = .failure(error ?? Failure("iPhone zwrócił pusty odczyt.")) }
                    done.signal()
                }
            }
            var waited = 0
            while done.wait(timeout: .now() + 0.5) == .timedOut {
                if control.cancelled { throw CancellationError() }
                try connected()
                waited += 1
                if waited > 240 { throw Failure("iPhone nie odpowiada od 2 minut.") }
            }
            guard let data = try answer.value?.get() else { throw Failure("iPhone zwrócił pusty odczyt.") }
            try consume(data)
            offset += Int64(data.count)
        }
    }

    private static func family(_ item: ICCameraItem) -> String? {
        item.name.map { (item.parentFolder?.name ?? "iPhone") + "/" + stem($0) }
    }

    private func unchanged(_ item: Item) throws {
        try connected()
        let same = locked {
            !altered.contains(item.id) && item.parts.allSatisfy { part in files[part.id].map { Int64($0.fileSize) == part.size } ?? false }
        }
        guard same else { throw Failure("Zestaw na iPhonie zmienił się po odczytaniu listy. Odczytaj ją ponownie.") }
    }

    private func note(_ items: [ICCameraItem]) {
        locked { if ready { altered.formUnion(items.compactMap(Self.family)) } }
    }

    func confirm(_ item: Item, hashes: [String: Data], _ control: Control) throws {
        try unchanged(item)
        for part in item.parts {
            var sum = Checksum()
            try read(item, part, control) { sum.add($0) }
            guard sum.value == hashes[part.id] else { throw Failure("Plik na iPhonie zmienił się po zapisie kopii.") }
        }
    }

    func remove(_ items: [Item], _ control: Control, verify: () throws -> Void, removed: (String) -> Void) throws {
        guard let device = locked({ device }) else { throw SourceLost("Utracono połączenie z iPhone’em.") }
        for item in items {
            try unchanged(item)
            try verify()
            let group = locked { item.parts.compactMap { files[$0.id] } }
            guard group.count == item.parts.count else { continue }
            let answer = Box<Int>(), problem = Box<Error>(), done = DispatchSemaphore(value: 0)
            DispatchQueue.main.async {
                _ = device.requestDeleteFiles(group, deleteFailed: { _ in }) { result, error in
                    answer.value = result[.successful]?.count ?? 0
                    problem.value = error
                    done.signal()
                }
            }
            guard done.wait(timeout: .now() + 120) == .success else { throw Failure("iPhone nie potwierdził usunięcia w ciągu 2 minut.") }
            if answer.value == group.count { removed(item.id) }
            else if device.iCloudPhotosEnabled {
                throw Failure("Na iPhonie działają Zdjęcia w iCloud, więc może on odmawiać usuwania przez kabel. Użyj źródła „Zdjęcia i iCloud”.")
            } else if let error = problem.value { throw error }
            else { throw Failure("iPhone usunął \(answer.value ?? 0) z \(group.count) plików pozycji \(item.name). Kopia w archiwum jest kompletna.") }
        }
    }

    // MARK: Zdarzenia urządzenia

    func deviceBrowser(_ browser: ICDeviceBrowser, didAdd device: ICDevice, moreComing: Bool) {
        guard let camera = device as? ICCameraDevice, camera.productKind == "iPhone", locked({ self.device == nil }) else { return }
        locked { self.device = camera }
        camera.delegate = self
        camera.mediaPresentation = .originalAssets
        camera.requestOpenSession()
    }
    func deviceBrowser(_ browser: ICDeviceBrowser, didRemove device: ICDevice, moreGoing: Bool) { didRemove(device) }
    func didRemove(_ device: ICDevice) { locked { if device === self.device { lost = true } } }
    func device(_ device: ICDevice, didOpenSessionWithError error: Error?) {
        if let error { locked { problem = "Nie można połączyć się z iPhone’em. Odblokuj go i wybierz „Ufaj”. \(error.localizedDescription)" } }
    }
    func device(_ device: ICDevice, didCloseSessionWithError error: Error?) { locked { lost = true } }
    func deviceDidBecomeReady(withCompleteContentCatalog device: ICCameraDevice) { locked { ready = true } }
    func cameraDeviceDidRemoveAccessRestriction(_ device: ICDevice) { locked { restricted = false } }
    func cameraDeviceDidEnableAccessRestriction(_ device: ICDevice) { locked { restricted = true } }
    func cameraDeviceDidChangeCapability(_ camera: ICCameraDevice) {}
    func cameraDevice(_ camera: ICCameraDevice, didAdd items: [ICCameraItem]) { note(items) }
    func cameraDevice(_ camera: ICCameraDevice, didRemove items: [ICCameraItem]) {}
    func cameraDevice(_ camera: ICCameraDevice, didRenameItems items: [ICCameraItem]) { note(items) }
    func cameraDevice(_ camera: ICCameraDevice, didReceiveThumbnail thumbnail: CGImage?, for item: ICCameraItem, error: Error?) {}
    func cameraDevice(_ camera: ICCameraDevice, didReceiveMetadata metadata: [AnyHashable: Any]?, for item: ICCameraItem, error: Error?) {}
    func cameraDevice(_ camera: ICCameraDevice, didReceivePTPEvent eventData: Data) {}

    func close() {
        let camera = locked { device }
        DispatchQueue.main.async { [browser] in
            camera?.requestCloseSession()
            browser.stop()
        }
    }
}
