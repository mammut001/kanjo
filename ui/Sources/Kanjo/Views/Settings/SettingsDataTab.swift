import SwiftUI
import KanjoCore

struct SettingsDataTab: View {
    @EnvironmentObject var store: ReportStore
    @Environment(\.isSnapshotMode) private var isSnapshotMode

    @AppStorage(SettingsKeys.sourceKind, store: AppDefaults.store) private var sourceKind =
        (DefaultPaths.cliDirectoryExists ? SourceKind.cli : SourceKind.file).rawValue
    @AppStorage(SettingsKeys.filePath, store: AppDefaults.store) private var filePath = ""
    @AppStorage(SettingsKeys.cliCommand, store: AppDefaults.store) private var cliCommand = CLIDataSource.defaultCommand
    @AppStorage(SettingsKeys.cliWorkingDirectory, store: AppDefaults.store) private var cliWorkingDirectory = ""
    @AppStorage(SettingsKeys.refreshMinutes, store: AppDefaults.store) private var refreshMinutes = 30
    @AppStorage(SettingsKeys.backgroundRefreshSeconds, store: AppDefaults.store) private var backgroundRefreshSeconds = BackgroundRefreshInterval.defaultValue.rawValue

    @State private var showsCLIOptions: Bool

    private let intervals = [0, 15, 30, 60]

    init() {
        let cmd = (AppDefaults.store.string(forKey: SettingsKeys.cliCommand) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let dir = (AppDefaults.store.string(forKey: SettingsKeys.cliWorkingDirectory) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let hasCustomCmd = !cmd.isEmpty && cmd != CLIDataSource.defaultCommand
        _showsCLIOptions = State(initialValue: hasCustomCmd || !dir.isEmpty)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: Metrics.sectionSpacing) {
            PanelSection(L10n.tr("settings.section.refresh"), inset: true) {
                Picker(L10n.tr("settings.background_refresh"), selection: $backgroundRefreshSeconds) {
                    ForEach(BackgroundRefreshInterval.allCases) { interval in
                        Text(L10n.tr(interval.labelKey)).tag(interval.rawValue)
                    }
                }
                .font(.system(size: 12))
                .onChange(of: backgroundRefreshSeconds) { newValue in
                    store.applyBackgroundInterval(newValue)
                }
                SettingsNote(L10n.tr("settings.background_refresh_note"))

                Picker(L10n.tr("settings.auto_refresh"), selection: $refreshMinutes) {
                    ForEach(intervals, id: \.self) { m in
                        Text(m == 0 ? L10n.tr("settings.refresh_off") : L10n.tr("settings.refresh_minutes", m)).tag(m)
                    }
                }
                .font(.system(size: 12))
                .onChange(of: refreshMinutes) { _ in
                    store.restartTimer()
                }
                SettingsNote(L10n.tr("settings.refresh_note"))
            }

            PanelSection(L10n.tr("settings.section.data_source"), inset: true) {
                Picker("Source", selection: $sourceKind) {
                    ForEach(SourceKind.allCases) { Text($0.label).tag($0.rawValue) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .onChange(of: sourceKind) { _ in
                    store.applySettings()
                }

                if sourceKind == SourceKind.cli.rawValue {
                    SettingsNote(DefaultPaths.cliDescription(customDirectory: cliWorkingDirectory, customCommand: cliCommand))
                    DisclosureGroup(L10n.tr("settings.cli.advanced"), isExpanded: $showsCLIOptions) {
                        VStack(alignment: .leading, spacing: 8) {
                            SettingsField(
                                label: L10n.tr("settings.command"),
                                text: $cliCommand,
                                placeholder: CLIDataSource.defaultCommand,
                                onSubmit: { store.applySettings() }
                            )
                            HStack(alignment: .bottom) {
                                SettingsField(
                                    label: L10n.tr("settings.working_directory"),
                                    text: $cliWorkingDirectory,
                                    placeholder: DefaultPaths.resolvedCLIDirectory()?.path ?? L10n.tr("settings.inherit"),
                                    onSubmit: { store.applySettings() }
                                )
                                Button(L10n.tr("settings.choose")) {
                                    if let p = SettingsFileChooser.chooseFolder() {
                                        cliWorkingDirectory = p
                                    }
                                }
                            }
                            SettingsNote(L10n.tr("settings.cli_note"))
                            Text(L10n.tr("settings.disk_command", derivedDiskCommand))
                                .font(.system(size: 10.5, design: .monospaced))
                                .foregroundStyle(.secondary)
                                .textSelection(.enabled)
                                .fixedSize(horizontal: false, vertical: true)
                                .hoverTip(L10n.tr("settings.disk_command_help"))
                        }
                        .padding(.top, 8)
                    }
                    .font(.system(size: 12))
                } else {
                    HStack(alignment: .bottom) {
                        SettingsField(
                            label: L10n.tr("settings.json_file"),
                            text: $filePath,
                            placeholder: DefaultPaths.sampleFixture.path,
                            onSubmit: { store.applySettings() }
                        )
                        Button(L10n.tr("settings.choose")) {
                            if let p = SettingsFileChooser.chooseFile() {
                                filePath = p
                            }
                        }
                    }
                    SettingsNote(L10n.tr("settings.file_note"))
                }

                HStack {
                    Spacer()
                    Button(L10n.tr("settings.apply_refresh")) { store.applySettings() }
                        .keyboardShortcut(.defaultAction)
                        .buttonStyle(.borderedProminent)
                        .controlSize(.small)
                }
            }

            Text(L10n.tr("settings.current_source", currentSourceDescription))
                .font(.system(size: 10.5))
                .foregroundStyle(.secondary)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, Metrics.rowInset)
        }
    }

    /// 磁盘页用的命令：导出命令里最后一个 `export` 换成 `disk --json`。
    private var derivedDiskCommand: String {
        let trimmed = cliCommand.trimmingCharacters(in: .whitespaces)
        let base = trimmed.isEmpty ? CLIDataSource.defaultCommand : trimmed
        return DiskCommand.report(from: base)
    }

    /// 底部「Current source」：截图模式只露 `--data` 文件名，正常运行仍用完整描述。
    private var currentSourceDescription: String {
        if let path = store.dataOverride?.path {
            return DataOverrideDisplay.fileDataSourceDescription(path: path, snapshot: isSnapshotMode)
        }
        return store.sourceDescription
    }
}
