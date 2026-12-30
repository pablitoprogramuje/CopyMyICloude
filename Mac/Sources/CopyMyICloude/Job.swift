import AppKit
import CopyCore
import SwiftUI

enum Kind: String, CaseIterable, Identifiable {
    case photos = "Zdjęcia i iCloud", phone = "iPhone przez USB", folder = "Folder lub iCloud Drive"
    var id: String { rawValue }
    var icon: String { switch self { case .photos: "icloud"; case .phone: "iphone"; case .folder: "folder" } }
}

/// Lista i zadanie jednego źródła. Źródła pracują niezależnie od siebie.
@MainActor final class Job: ObservableObject {
    enum Phase: Equatable { case idle, scanning, copying, cleaning }
    let kind: Kind
    @Published var phase = Phase.idle
    @Published var items: [Item] = []
    @Published var selection: Set<String> = []
    @Published var message = "Odczytaj listę plików."
    @Published var snapshot = Snapshot()
    @Published var paused = false
    @Published var removeAfter = false
    @Published var asking = false
    @Published var error: String?
    @Published var folder: URL?
    @Published var speed = 0.0
    @Published var destination: URL? { didSet { UserDefaults.standard.set(destination?.path, forKey: "cel-" + kind.rawValue) } }
    private(set) var total: Int64 = 0
    private(set) var count = 0
    private(set) var removable: [Item] = []
    private var source: Source?
    private var control = Control()
    private var transfer: Transfer?
    private var timer: Timer?
    private var samples: [(Date, Int64)] = []

    init(_ kind: Kind) {
        self.kind = kind
        destination = UserDefaults.standard.string(forKey: "cel-" + kind.rawValue).map { URL(fileURLWithPath: $0) }
    }

    var busy: Bool { phase != .idle }
    var progress: Double {
        if total > 0 { return min(1, Double(snapshot.processed) / Double(total)) }
        return count > 0 ? Double(snapshot.completed) / Double(count) : 0
    }
    var badge: String {
        switch phase {
        case .idle: ""
        case .scanning: "odczyt"
        case .copying: paused ? "pauza" : "\(Int(progress * 100))%"
        case .cleaning: "usuwanie"
        }
    }

    private func background(_ work: @escaping () throws -> Void, _ done: @escaping @MainActor (Error?) -> Void) {
        // Osobny wątek, bo odczyty blokują i nie mogą zająć wspólnej puli.
        Thread.detachNewThread {
            var failure: Error?
            do { try work() } catch { failure = error }
            DispatchQueue.main.async { MainActor.assumeIsolated { done(failure) } }
        }
    }

    func scan() {
        guard !busy else { return }
        if kind == .folder, folder == nil { pickFolder(); if folder == nil { return } }
        (source as? PhoneSource)?.close()
        let source: Source
        switch kind {
        case .photos: source = PhotosSource()
        case .phone: source = PhoneSource()
        case .folder: source = FolderSource(folder!)
        }
        self.source = source
        control = Control()
        let control = control
        phase = .scanning; message = "Odczytuję listę"; items = []; selection = []; snapshot = Snapshot(); transfer = nil
        var result: [Item] = []
        background({
            result = try source.scan(control) { text in DispatchQueue.main.async { self.message = text } }
        }) { [self] failure in
            phase = .idle
            items = result
            message = failure == nil ? "Pozycje: \(result.count)" : "Nie odczytano listy."
            show(failure)
        }
    }

    func start() {
        guard !busy, let source, let destination, !selection.isEmpty else { return }
        let chosen = items.filter { selection.contains($0.id) }
        control = Control(); paused = false; samples = []
        total = chosen.contains { $0.parts.contains { $0.size < 0 } } ? 0 : chosen.reduce(0) { $0 + $1.size }
        count = chosen.count
        let transfer = Transfer(source: source, destination: destination, items: chosen, catalog: items, control: control)
        self.transfer = transfer
        phase = .copying
        follow()
        background({ try transfer.copy() }) { [self] failure in
            finish()
            show(failure)
            guard failure == nil else { message = "Zatrzymano. Gotowe kopie pozostały na dysku."; return }
            message = "Gotowe: \(snapshot.completed - snapshot.errors) z \(count). Błędy: \(snapshot.errors)."
            if removeAfter {
                removable = transfer.removable()
                if removable.isEmpty { message += " Nie ma pozycji, które można bezpiecznie usunąć." } else { asking = true }
            }
        }
    }

    func clean() {
        guard !busy, let transfer else { return }
        control.setPaused(false); paused = false
        phase = .cleaning
        follow()
        background({ try transfer.clean() }) { [self] failure in
            finish()
            message = "Usunięto: \(snapshot.removed). Pozostawiono w źródle: \(count - snapshot.removed)."
            items.removeAll { snapshot.states[$0.id] == .removed }
            selection.formIntersection(items.map(\.id))
            show(failure)
        }
    }

    func togglePause() { paused.toggle(); control.setPaused(paused) }
    func stop() { control.cancel() }

    private func show(_ failure: Error?) {
        if let failure, !(failure is CancellationError) { error = failure.localizedDescription }
    }

    private func follow() {
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: 0.4, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.refresh() }
        }
    }

    private func refresh() {
        guard let transfer else { return }
        snapshot = transfer.snapshot
        samples.append((Date(), snapshot.written))
        samples.removeAll { $0.0.timeIntervalSinceNow < -5 }
        if let first = samples.first, let last = samples.last, last.0 > first.0 {
            speed = Double(last.1 - first.1) / last.0.timeIntervalSince(first.0)
        }
    }

    private func finish() { timer?.invalidate(); timer = nil; refresh(); speed = 0; phase = .idle }

    static func choose(_ title: String, _ start: URL?) -> URL? {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.canCreateDirectories = true
        panel.message = title; panel.prompt = "Wybierz"; panel.directoryURL = start
        return panel.runModal() == .OK ? panel.url : nil
    }
    func pickFolder() {
        let drive = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Mobile Documents/com~apple~CloudDocs")
        folder = Self.choose("Wskaż folder źródłowy. iCloud Drive otworzy się od razu.", folder ?? drive) ?? folder
    }
    func pickDestination() { destination = Self.choose("Wskaż folder na dysku lub NAS.", destination ?? URL(fileURLWithPath: "/Volumes")) ?? destination }
}
