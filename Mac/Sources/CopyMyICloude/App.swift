import AppKit
import CopyCore
import SwiftUI

@MainActor final class Jobs: ObservableObject {
    static let shared = Jobs()
    let all = Kind.allCases.map(Job.init)
    var busy: Bool { all.contains(where: \.busy) }
}

final class Delegate: NSObject, NSApplicationDelegate {
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
    @MainActor func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard Jobs.shared.busy else { return .terminateNow }
        let alert = NSAlert()
        alert.messageText = "Trwa zadanie. Zakończyć mimo to?"
        alert.informativeText = "Gotowe kopie pozostaną. Niedokończony plik zostanie skopiowany od początku."
        alert.addButton(withTitle: "Pracuj dalej")
        alert.addButton(withTitle: "Zakończ")
        return alert.runModal() == .alertSecondButtonReturn ? .terminateNow : .terminateCancel
    }
}

@main struct CopyMyICloudeApp: App {
    @NSApplicationDelegateAdaptor(Delegate.self) private var delegate
    var body: some Scene {
        Window("CopyMyICloude", id: "glowne") { ContentView() }
            .defaultSize(width: 1080, height: 700)
            .commands { CommandGroup(replacing: .appInfo) { AboutButton() } }
        Window("O aplikacji", id: "oaplikacji") { AboutView() }
            .windowResizability(.contentSize)
    }
}

struct AboutButton: View {
    @Environment(\.openWindow) private var open
    var body: some View { Button("O aplikacji CopyMyICloude") { open(id: "oaplikacji") } }
}

struct AboutView: View {
    static let releases = [("1.0.0", "Pierwsza wersja na macOS: Zdjęcia i iCloud, iPhone przez USB oraz foldery.")]
    private func value(_ key: String) -> String { Bundle.main.object(forInfoDictionaryKey: key) as? String ?? "?" }
    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 16) {
                Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 72, height: 72)
                VStack(alignment: .leading, spacing: 3) {
                    Text("CopyMyICloude").font(.title.bold())
                    Text("Wersja \(value("CFBundleShortVersionString"))  •  \(value("CFBundleVersion"))").foregroundStyle(.secondary)
                }
            }
            Text("Kopiowanie zdjęć i filmów z iPhone’a oraz iCloud na dysk lub NAS, ze sprawdzaniem każdej kopii. Ta wersja niczego nie usuwa ze źródła.")
                .fixedSize(horizontal: false, vertical: true)
            Text("Autor: **pablitoprogramuje**")
            HStack(spacing: 18) {
                Link("pablitoprogramuje.pl", destination: URL(string: "https://pablitoprogramuje.pl")!)
                Link("GitHub", destination: URL(string: "https://github.com/pablitoprogramuje")!)
            }
            Divider()
            Text("Historia wersji").font(.headline)
            ForEach(Self.releases, id: \.0) { release in
                HStack(alignment: .top) { Text(release.0).bold().frame(width: 52, alignment: .leading); Text(release.1) }
            }
        }
        .padding(24).frame(width: 460)
    }
}
