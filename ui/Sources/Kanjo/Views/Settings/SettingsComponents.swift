import AppKit
import SwiftUI
import KanjoCore

enum SettingsTab: String, CaseIterable, Identifiable, Hashable {
    case general
    case subscriptions
    case sync
    case data

    var id: Self { self }

    var title: String {
        switch self {
        case .general: return L10n.tr("settings.tab.general")
        case .subscriptions: return L10n.tr("settings.tab.subscriptions")
        case .sync: return L10n.tr("settings.tab.sync")
        case .data: return L10n.tr("settings.tab.data")
        }
    }

    var anchor: String {
        "settings:\(rawValue)"
    }

    static func initialTab(scrollTo: String?, initiallyEditingAgent: String?) -> SettingsTab {
        if initiallyEditingAgent != nil {
            return .subscriptions
        }
        guard let scrollTo else {
            return .general
        }
        if scrollTo == SettingsView.bottomAnchor
            || scrollTo == SettingsTab.subscriptions.anchor
            || SubscriptionSettingsRoute.parse(scrollTo) != nil {
            return .subscriptions
        }
        if scrollTo == SettingsTab.sync.anchor {
            return .sync
        }
        if scrollTo == SettingsTab.data.anchor {
            return .data
        }
        return .general
    }
}

struct SettingsTabBar: View {
    @Binding var selection: SettingsTab

    var body: some View {
        HStack(spacing: 2) {
            ForEach(SettingsTab.allCases) { tab in
                let active = tab == selection
                Button {
                    withAnimation(.easeOut(duration: 0.15)) {
                        selection = tab
                    }
                } label: {
                    Text(tab.title)
                        .font(.system(size: 11, weight: active ? .semibold : .regular))
                        .foregroundStyle(active ? .primary : .secondary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 5)
                        .padding(.horizontal, 4)
                        .background(
                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                .fill(active ? Color.primary.opacity(0.14) : Color.clear)
                        )
                        .contentShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                }
                .buttonStyle(.plain)
            }
        }
        .padding(3)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(Color.primary.opacity(0.06))
        )
    }
}

struct SettingsNote: View {
    let text: String

    init(_ text: String) {
        self.text = text
    }

    var body: some View {
        Text(text)
            .font(.system(size: 10.5))
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }
}

struct SettingsField: View {
    let label: String
    @Binding var text: String
    let placeholder: String
    let onSubmit: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(label)
                .font(.system(size: 10.5))
                .foregroundStyle(.secondary)
            TextField(placeholder, text: $text)
                .textFieldStyle(.roundedBorder)
                .font(.system(size: 11, design: .monospaced))
                .onSubmit(onSubmit)
        }
    }
}

enum SettingsFileChooser {
    static func chooseFile() -> String? {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        NSApp.activate(ignoringOtherApps: true)
        return panel.runModal() == .OK ? panel.url?.path : nil
    }

    static func chooseFolder() -> String? {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        NSApp.activate(ignoringOtherApps: true)
        return panel.runModal() == .OK ? panel.url?.path : nil
    }
}
