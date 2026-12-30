import CopyCore
import SwiftUI

func bytes(_ value: Int64) -> String { ByteCountFormatter.string(fromByteCount: value, countStyle: .file) }

struct ContentView: View {
    @State private var kind: Kind? = .photos
    var body: some View {
        NavigationSplitView {
            List(selection: $kind) {
                Section("Źródło") {
                    ForEach(Jobs.shared.all, id: \.kind) { SourceRow(job: $0).tag($0.kind) }
                }
            }
            .navigationSplitViewColumnWidth(min: 230, ideal: 250)
            .safeAreaInset(edge: .bottom) {
                HStack {
                    AboutButton().buttonStyle(.link)
                    Spacer()
                    Button("Raporty") {
                        try? FileManager.default.createDirectory(at: Paths.reports, withIntermediateDirectories: true)
                        NSWorkspace.shared.open(Paths.reports)
                    }.buttonStyle(.link)
                }.padding(12)
            }
        } detail: {
            if let job = Jobs.shared.all.first(where: { $0.kind == kind }) { JobView(job: job).id(job.kind) }
        }
        .frame(minWidth: 900, minHeight: 560)
    }
}

struct SourceRow: View {
    @ObservedObject var job: Job
    var body: some View {
        HStack { Label(job.kind.rawValue, systemImage: job.kind.icon); Spacer(); Text(job.badge).foregroundStyle(.secondary).font(.caption) }
    }
}

struct JobView: View {
    @ObservedObject var job: Job
    @State private var search = ""
    private var visible: [Item] {
        search.isEmpty ? job.items : job.items.filter { $0.name.localizedCaseInsensitiveContains(search) || $0.folder.localizedCaseInsensitiveContains(search) }
    }

    var body: some View {
        VStack(spacing: 0) {
            table
            Divider()
            panel.padding(16)
        }
        .navigationTitle(job.kind.rawValue)
        .searchable(text: $search, prompt: "Szukaj w nazwach i folderach")
        .toolbar {
            if job.kind == .folder { Button("Wskaż folder", systemImage: "folder.badge.gearshape") { job.pickFolder(); job.scan() }.disabled(job.busy) }
            Button("Odczytaj pliki", systemImage: "arrow.clockwise") { job.scan() }.disabled(job.busy)
        }
        .alert("Nie udało się dokończyć", isPresented: Binding(get: { job.error != nil }, set: { if !$0 { job.error = nil } })) {
            Button("OK") {}
        } message: { Text(job.error ?? "") }
        .alert("Usunąć sprawdzone pozycje ze źródła?", isPresented: $job.asking) {
            Button("Usuń: \(job.removable.count)", role: .destructive) { job.clean() }
            Button("Nie usuwaj", role: .cancel) {}
        } message: { Text(question) }
    }

    private var question: String {
        let left = job.count - job.removable.count
        let place = switch job.kind {
        case .photos: "Zdjęcia znikną ze wszystkich urządzeń z tym iCloud i trafią do „Ostatnio usunięte”. System zapyta o zgodę jeszcze raz."
        case .phone: "Pliki zostaną trwale usunięte z iPhone’a."
        case .folder: "Pliki trafią do Kosza."
        }
        return "Każda z tych pozycji ma kompletną kopię w archiwum. Przed usunięciem kopie zostaną sprawdzone ponownie.\n\n\(place)"
            + (left > 0 ? "\n\nPozostanie w źródle: \(left)." : "")
    }

    private var table: some View {
        Table(visible, selection: $job.selection) {
            TableColumn("Nazwa") { Text($0.name).help($0.parts.map(\.name).joined(separator: "\n")) }
            TableColumn("Folder") { Text($0.folder).foregroundStyle(.secondary) }.width(110)
            TableColumn("Pliki") { Text("\($0.parts.count)").monospacedDigit() }.width(44)
            TableColumn("Rozmiar") { Text($0.parts.contains { $0.size < 0 } ? "—" : bytes($0.size)).monospacedDigit() }.width(90)
            TableColumn("Stan") { item in
                let state = job.snapshot.states[item.id]
                Text(state?.rawValue ?? (item.keep == nil ? "Gotowy" : "Tylko kopia"))
                    .foregroundStyle(state == .failed ? .red : .primary)
                    .help(job.snapshot.details[item.id] ?? item.keep ?? "")
            }.width(100)
        }
        .disabled(job.busy)
        .overlay {
            if job.items.isEmpty {
                ContentUnavailableView {
                    Label(job.phase == .scanning ? job.message : "Brak listy", systemImage: job.kind.icon)
                } description: { Text(hint) } actions: {
                    if !job.busy { Button("Odczytaj pliki") { job.scan() }.buttonStyle(.borderedProminent) }
                }
            }
        }
    }

    private var hint: String {
        switch job.kind {
        case .photos: "Oryginały z biblioteki Zdjęć, w razie potrzeby pobierane z iCloud."
        case .phone: "Podłącz iPhone’a kablem, odblokuj go i wybierz „Ufaj”."
        case .folder: "Wskaż folder na dysku albo w iCloud Drive."
        }
    }

    private var panel: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Zaznaczono: \(job.selection.count)")
                Button("Zaznacz widoczne") { job.selection.formUnion(visible.map(\.id)) }
                Button("Pierwsze 10") { job.selection = Set(visible.prefix(10).map(\.id)) }
                Button("Wyczyść") { job.selection = [] }
                Spacer()
                Text(job.destination?.path ?? "Nie wybrano folderu").lineLimit(1).truncationMode(.head).foregroundStyle(.secondary)
                Button("Zapisz w…") { job.pickDestination() }
            }.disabled(job.busy)
            ProgressView(value: job.progress)
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(job.phase == .copying || job.phase == .cleaning ? job.snapshot.current : job.message).lineLimit(1)
                    if job.count > 0 {
                        Text("Ukończono \(job.snapshot.completed) z \(job.count)  •  błędy: \(job.snapshot.errors)  •  \(bytes(Int64(job.speed)))/s")
                            .font(.caption).foregroundStyle(.secondary).monospacedDigit()
                    }
                }
                Spacer()
                Toggle("Zapytaj o usunięcie po kopiowaniu", isOn: $job.removeAfter).disabled(job.busy)
                if job.busy {
                    if job.phase != .scanning { Button(job.paused ? "Wznów" : "Pauza") { job.togglePause() } }
                    Button("Zatrzymaj") { job.stop() }
                } else {
                    Button("Kopiuj") { job.start() }
                        .buttonStyle(.borderedProminent).disabled(job.selection.isEmpty || job.destination == nil)
                }
            }
        }
    }
}
