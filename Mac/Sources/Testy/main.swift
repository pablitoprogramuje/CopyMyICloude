import CopyCore
import CryptoKit
import Foundation

let base = FileManager.default.temporaryDirectory.resolvingSymlinksInPath().appendingPathComponent("CopyMyICloude-testy-\(UUID().uuidString)")
try FileManager.default.createDirectory(at: base, withIntermediateDirectories: true)
var number = 0
func check(_ condition: Bool, _ name: String) {
    guard condition else {
        print("BŁĄD: \(name)")
        try? FileManager.default.removeItem(at: base)
        exit(1)
    }
    number += 1
    print("OK \(number). \(name)")
}
func fails(_ work: () throws -> Void) -> Bool { do { try work(); return false } catch { return true } }

/// Źródło w pamięci z wymuszanymi awariami.
final class Simulated: Source, @unchecked Sendable {
    let root: URL? = nil
    var workers = 1, exactSizes = true, batchRemoval = false
    var data: [String: Data] = [:]
    var broken: Set<String> = [], short: Set<String> = [], refused: Set<String> = []
    var lostAt: String?
    var changed: String?
    var removed: [[String]] = []
    var onRead: (() -> Void)?
    var onConfirm: ((String) -> Void)?
    func scan(_ control: Control, progress: @escaping (String) -> Void) throws -> [Item] { [] }
    func read(_ item: Item, _ part: Part, _ control: Control, consume: @escaping (Data) throws -> Void) throws {
        onRead?()
        if part.id == lostAt { throw SourceLost("odłączono") }
        if broken.contains(part.id) { throw Failure("awaria") }
        let bytes = data[part.id]!
        try consume(bytes.prefix(bytes.count / 2))
        if !short.contains(part.id) { try consume(bytes.suffix(from: bytes.count / 2)) }
    }
    func confirm(_ item: Item, hashes: [String: Data], _ control: Control) throws {
        onConfirm?(item.id)
        if item.id == changed { throw Failure("zmiana") }
    }
    var onFinal: (() -> Void)?
    var failAfter: Int?
    func remove(_ items: [Item], _ control: Control, verify: () throws -> Void, removed done: (String) -> Void) throws {
        onFinal?()
        try verify()
        removed.append(items.map(\.id))
        for (index, item) in items.enumerated() where !refused.contains(item.id) {
            if index == failAfter { throw SourceLost("odłączono") }
            done(item.id)
        }
    }
}
func item(_ source: Simulated, _ id: String, _ names: [String], family: String? = nil, keep: String? = nil, folder: String = "2026-05") -> Item {
    Item(id: id, folder: folder, name: names[0], date: nil, parts: names.map { name in
        let bytes = Data((0..<3000).map { _ in UInt8.random(in: 0...255) })
        source.data[id + name] = bytes
        return Part(id: id + name, name: name, size: Int64(bytes.count), modified: Date(timeIntervalSince1970: 1_700_000_000))
    }, family: family, keep: keep)
}
func job(_ source: Source, _ items: [Item], _ folder: String, catalog: [Item]? = nil, control: Control = Control(), removal: Bool = true) -> Transfer {
    Transfer(source: source, destination: base.appendingPathComponent(folder), items: items, catalog: catalog ?? items,
             control: control, reports: base.appendingPathComponent("Raporty"), removal: removal)
}
func files(_ folder: String) -> [String] {
    (FileManager.default.enumerator(atPath: base.appendingPathComponent(folder).path)?.allObjects as? [String] ?? []).sorted()
}

do {
    let source = Simulated()
    let live = item(source, "a", ["IMG_1.HEIC", "IMG_1.MOV"]), other = item(source, "b", ["IMG_1.HEIC"])
    let first = job(source, [live, other], "kolizja")
    try first.copy()
    check(first.snapshot.errors == 0 && files("kolizja").count == 4, "Live Photo i kolizja nazw bez nadpisania")
    check(try Data(contentsOf: first.receipts(for: "a")[1].file) == source.data["aIMG_1.MOV"], "zgodne bajty filmu Live")
    let second = job(source, [live, other], "kolizja")
    try second.copy()
    check(second.snapshot.states.values.allSatisfy { $0 == .existing } && files("kolizja").count == 4, "wznowienie rozpoznaje gotowe kopie")
    check(try String(contentsOf: second.report, encoding: .utf8).split(separator: "\n").count == 3, "raport zawiera każdy plik")
}
do {
    let source = Simulated()
    let good = item(source, "a", ["a.jpg"]), half = item(source, "b", ["b.heic", "b.mov"]), kept = item(source, "c", ["c.jpg"], keep: "powód")
    let locked = job(source, [good], "tylko kopia", removal: false)
    try locked.copy()
    check(locked.removable().isEmpty && fails { try locked.clean() } && source.removed.isEmpty, "wyłączone usuwanie")
    let one = item(source, "d", ["d1.jpg"], family: "seria"), two = item(source, "e", ["d2.jpg"], family: "seria")
    source.broken = ["bb.mov"]
    let task = job(source, [good, half, kept, one], "usuwanie", catalog: [good, half, kept, one, two])
    check(task.removable().isEmpty && fails { try task.clean() }, "usuwanie zablokowane przed kopiowaniem")
    try task.copy()
    check(task.snapshot.errors == 1 && task.removable().map(\.id) == ["a"], "do usunięcia tylko kompletne pozycje i serie")
    try task.clean()
    check(source.removed == [["a"]] && task.snapshot.states["c"] == .kept && task.snapshot.states["d"] == .kept, "pozostałe pozycje zachowane")
    check(!files("usuwanie").contains { $0.hasSuffix(".partial") }, "brak plików tymczasowych po błędzie")
}
for batch in [false, true] {
    let source = Simulated()
    source.batchRemoval = batch
    let items = ["a", "b", "c"].map { item(source, $0, [$0 + ".jpg"]) }
    let task = job(source, items, "zmiana\(batch)")
    try task.copy()
    try Data("inna treść".utf8).write(to: task.receipts(for: "b")[0].file)
    check(fails { try task.clean() } && source.removed == (batch ? [] : [["a"]]), "zmieniona kopia zatrzymuje usuwanie (wspólne: \(batch))")
}
do {
    let source = Simulated()
    let items = ["a", "b"].map { item(source, $0, [$0 + ".jpg"]) }
    source.changed = "a"
    let task = job(source, items, "źródło")
    try task.copy()
    check(fails { try task.clean() } && source.removed.isEmpty, "zmienione źródło blokuje usuwanie")
    let refusing = Simulated()
    refusing.batchRemoval = true
    let more = ["a", "b"].map { item(refusing, $0, [$0 + ".jpg"]) }
    refusing.refused = ["b"]
    let next = job(refusing, more, "odmowa")
    try next.copy()
    check(fails { try next.clean() } && next.snapshot.removed == 1 && next.snapshot.states["b"] == .kept, "brak potwierdzenia nie liczy się jako usunięcie")
}
do {
    let source = Simulated()
    let items = ["a", "b", "c"].map { item(source, $0, [$0 + ".jpg"]) }
    source.lostAt = "bb.jpg"
    let task = job(source, items, "utrata")
    check(fails { try task.copy() } && task.snapshot.completed == 2 && task.removable().isEmpty, "utrata urządzenia zatrzymuje kopiowanie")
    let cut = Simulated()
    let short = item(cut, "a", ["a.jpg"])
    cut.short = ["aa.jpg"]
    let shorter = job(cut, [short], "krótki")
    try shorter.copy()
    check(shorter.snapshot.errors == 1 && files("krótki") == ["2026-05"], "niepełny odczyt nie tworzy kopii")
}
do {
    let source = Simulated()
    source.batchRemoval = true
    let items = ["a", "b"].map { item(source, $0, [$0 + ".jpg"]) }
    let task = job(source, items, "podmiana")
    try task.copy()
    source.onConfirm = { if $0 == "b" { try? Data(count: 3000).write(to: task.receipts(for: "a")[0].file) } }
    check(fails { try task.clean() } && source.removed.isEmpty, "zmiana sprawdzonej kopii w trakcie kontroli partii")
    let late = Simulated()
    late.batchRemoval = true
    let set = ["a", "b"].map { item(late, $0, [$0 + ".jpg"]) }
    let last = job(late, set, "ostatnia chwila")
    try last.copy()
    late.onFinal = { try? FileManager.default.removeItem(at: last.receipts(for: "a")[0].file) }
    check(fails { try last.clean() } && late.removed.isEmpty, "zniknięcie kopii tuż przed żądaniem usunięcia")
    let partly = Simulated()
    partly.batchRemoval = true
    partly.failAfter = 1
    let two = ["a", "b"].map { item(partly, $0, [$0 + ".jpg"]) }
    let broken = job(partly, two, "przerwane")
    try broken.copy()
    check(fails { try broken.clean() } && broken.snapshot.removed == 1 && broken.snapshot.states["a"] == .removed, "częściowe usunięcie jest rozliczone")
    let control = Control(), stopping = Simulated()
    stopping.batchRemoval = true
    let more = ["a", "b"].map { item(stopping, $0, [$0 + ".jpg"]) }
    let next = job(stopping, more, "stop usuwania", control: control)
    try next.copy()
    stopping.onConfirm = { if $0 == "b" { control.cancel() } }
    check(fails { try next.clean() } && stopping.removed.isEmpty, "zatrzymanie przed wysłaniem żądania usunięcia")
}
do {
    let source = Simulated(), control = Control()
    let items = ["a", "b"].map { item(source, $0, [$0 + ".jpg"]) }
    source.onRead = { control.cancel() }
    let task = job(source, items, "stop", control: control)
    check(fails { try task.copy() } && task.snapshot.completed == 0, "zatrzymanie przerywa zadanie")
    let pause = Control()
    pause.setPaused(true)
    source.onRead = nil
    let waiting = job(source, items, "pauza", control: pause)
    let done = DispatchSemaphore(value: 0)
    Thread.detachNewThread { try? waiting.copy(); done.signal() }
    check(done.wait(timeout: .now() + 0.5) == .timedOut && waiting.snapshot.completed == 0, "pauza wstrzymuje kopiowanie")
    pause.setPaused(false)
    check(done.wait(timeout: .now() + 10) == .success && waiting.snapshot.completed == 2, "wznowienie kończy zadanie")
}
do {
    let source = Simulated()
    source.workers = 3
    let items = (0..<60).map { item(source, "\($0)", ["ta sama.jpg"]) }
    let task = job(source, items, "równolegle")
    try task.copy()
    check(task.snapshot.errors == 0 && files("równolegle").count == 61, "równoległe kopie o tej samej nazwie")
}
do {
    check(Paths.safe("a/b:c?.jpg") == "a_b_c_.jpg" && Paths.safe("..") == "plik" && Paths.safe("Żółć 1.heic") == "Żółć 1.heic", "bezpieczne nazwy")
    let folder = base.appendingPathComponent("folder")
    try FileManager.default.createDirectory(at: folder.appendingPathComponent("pod"), withIntermediateDirectories: true)
    try Data("treść".utf8).write(to: folder.appendingPathComponent("pod/plik.txt"))
    check(fails { _ = try Paths.prepare(source: folder, destination: folder.appendingPathComponent("cel")) }, "cel wewnątrz źródła")
    check(fails { _ = try Paths.prepare(source: nil, destination: URL(fileURLWithPath: "/Volumes/nie-ma-\(UUID().uuidString)/x")) }, "niepodłączony dysk")
    let outside = base.appendingPathComponent("obcy"), archive = base.appendingPathComponent("z łączem")
    for url in [outside, archive] { try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true) }
    try FileManager.default.createSymbolicLink(at: archive.appendingPathComponent("2026-05"), withDestinationURL: outside)
    let simulated = Simulated()
    let linked = job(simulated, [item(simulated, "a", ["a.jpg"], folder: "2026-05/pod")], "z łączem")
    try linked.copy()
    check(linked.snapshot.errors == 1 && files("obcy").isEmpty, "łącze w archiwum nie przenosi zapisu")
    let source = FolderSource(folder)
    let list = try source.scan(Control()) { _ in }
    let task = job(source, list, "z folderu")
    try task.copy()
    check(list.count == 1 && files("z folderu").contains("pod/plik.txt"), "kopiowanie folderu z zachowaniem struktury")
    let copied = base.appendingPathComponent("z folderu/pod")
    try FileManager.default.removeItem(at: copied)
    try FileManager.default.createSymbolicLink(at: copied, withDestinationURL: folder.appendingPathComponent("pod"))
    check(fails { try task.clean() } && FileManager.default.fileExists(atPath: folder.appendingPathComponent("pod/plik.txt").path), "archiwum podmienione na łącze do źródła")
    try FileManager.default.removeItem(at: copied)
    let again = job(source, list, "drugie")
    try again.copy()
    let sub = folder.appendingPathComponent("pod"), second = base.appendingPathComponent("drugie/pod")
    let saved = folder.appendingPathComponent("zapas")
    try FileManager.default.moveItem(at: sub, to: saved)
    try FileManager.default.createSymbolicLink(at: sub, withDestinationURL: second)
    check(fails { try again.clean() } && FileManager.default.fileExists(atPath: second.appendingPathComponent("plik.txt").path), "źródło podmienione na łącze do archiwum")
    try FileManager.default.removeItem(at: sub)
    try FileManager.default.moveItem(at: saved, to: sub)
    let library = folder.appendingPathComponent("Test.photoslibrary")
    try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
    check(fails { _ = try FolderSource(library).scan(Control()) { _ in } }, "biblioteka Zdjęć nie jest zwykłym folderem")
    try Data("zmiana".utf8).write(to: folder.appendingPathComponent("pod/plik.txt"))
    check(fails { try again.clean() } && FileManager.default.fileExists(atPath: folder.appendingPathComponent("pod/plik.txt").path), "zmieniony plik źródłowy zostaje")
}
try FileManager.default.removeItem(at: base)
print("Zakończono pomyślnie. Liczba prób: \(number).")
