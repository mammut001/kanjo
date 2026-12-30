import SwiftUI
import KanjoCore

struct SettingsGeneralTab: View {
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var appLanguage = AppLanguage.system.rawValue
    @AppStorage(SettingsKeys.panelViewMode, store: AppDefaults.store) private var panelViewMode = PanelViewMode.projects.rawValue
    @AppStorage(SettingsKeys.appAppearance, store: AppDefaults.store) private var appAppearance = AppAppearance.defaultValue.rawValue
    @AppStorage(SettingsKeys.menuBarMode, store: AppDefaults.store) private var menuBarMode = MenuBarMode.cost.rawValue
    @AppStorage(SettingsKeys.showAmountInMenuBar, store: AppDefaults.store) private var showAmount = true
    @AppStorage(SettingsKeys.showRangeInMenuBar, store: AppDefaults.store) private var showRangeInMenuBar = false
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @StateObject private var updates = UpdateController.shared
    @StateObject private var loginItem = LoginItem.shared

    private var menuBarToggleTitle: String {
        menuBarMode == MenuBarMode.tokens.rawValue
            ? L10n.tr("settings.show_menu_bar_tokens")
            : L10n.tr("settings.show_menu_bar_cost")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: Metrics.sectionSpacing) {
            PanelSection(L10n.tr("settings.section.general"), inset: true) {
                Picker(L10n.tr("settings.language"), selection: $appLanguage) {
                    ForEach(AppLanguage.allCases) { lang in
                        Text(lang.displayName).tag(lang.rawValue)
                    }
                }
                .font(.system(size: 12))

                Picker(L10n.tr("settings.panel_view"), selection: $panelViewMode) {
                    ForEach(PanelViewMode.allCases) { mode in
                        Text(mode.label).tag(mode.rawValue)
                    }
                }
                .font(.system(size: 12))

                Picker(L10n.tr("settings.appearance"), selection: $appAppearance) {
                    ForEach(AppAppearance.allCases) { mode in
                        Text(mode.label).tag(mode.rawValue)
                    }
                }
                .font(.system(size: 12))

                TideDivider().opacity(0.5)

                Picker(L10n.tr("settings.menu_bar_shows"), selection: $menuBarMode) {
                    ForEach(MenuBarMode.allCases) { mode in
                        Text(mode.label).tag(mode.rawValue)
                    }
                }
                .font(.system(size: 12))

                Toggle(menuBarToggleTitle, isOn: $showAmount)
                    .font(.system(size: 12))

                if showAmount {
                    Toggle(L10n.tr("settings.show_menu_bar_range"), isOn: $showRangeInMenuBar)
                        .font(.system(size: 12))
                }

                if loginItem.isAvailable {
                    TideDivider().opacity(0.5)
                    LoginItemToggleRow()
                }

                TideDivider().opacity(0.5)
                Button(L10n.tr("welcome.show_button")) {
                    WelcomeWindowController.shared.show()
                }
                .font(.system(size: 11))
            }

            PanelSection(L10n.tr("settings.section.projects"), inset: true) {
                let hidden = ProjectPrefs.parse(hiddenRaw).count
                HStack {
                    Text(L10n.tr("settings.hidden_projects_count", hidden))
                        .font(.system(size: 12))
                        .monospacedDigit()
                    Spacer()
                    Button(L10n.tr("settings.unhide_all")) { hiddenRaw = "" }
                        .disabled(hidden == 0)
                }
                SettingsNote(L10n.tr("settings.projects_note"))
            }

            if updates.isActive {
                PanelSection(L10n.tr("settings.section.updates"), inset: true) {
                    Text(L10n.tr("settings.updates.version", updates.formattedCurrentVersion))
                        .font(.system(size: 12).monospacedDigit())
                    Toggle(L10n.tr("settings.updates.automatic"), isOn: $updates.automaticallyChecksForUpdates)
                        .font(.system(size: 12))
                    HStack(spacing: 8) {
                        Button(L10n.tr("settings.updates.check_now")) { updates.checkForUpdates() }
                            .font(.system(size: 11))
                            .disabled(!updates.canCheckForUpdates)
                        if updates.isChecking {
                            ProgressView().controlSize(.small)
                        }
                        Spacer(minLength: 0)
                    }
                    SettingsNote(L10n.tr("settings.updates.last_check", updates.formattedLastCheckDate))
                    SettingsNote(L10n.tr("settings.updates.note"))
                }
            }
        }
    }
}
