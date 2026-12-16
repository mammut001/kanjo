namespace Kanjo.Core;

/// <summary>
/// Windows 版独有的文案覆盖：只放 Mac 版字符串表里没有、或必须按平台改写的句子。
/// 其余全部走 Mac 的 Localizable.strings（不复制翻译）。
/// </summary>
public static class WindowsL10n
{
    private static readonly Dictionary<string, Dictionary<string, string>> Overrides = new(StringComparer.Ordinal)
    {
        // 资源管理器没有「Finder」，菜单项直接说 Explorer。
        ["context.show_in_explorer"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Show in Explorer",
            ["zh-Hans"] = "在资源管理器中显示",
            ["fr"] = "Afficher dans l'Explorateur",
            ["ja"] = "エクスプローラーで表示",
            ["de"] = "Im Explorer anzeigen",
            ["es"] = "Mostrar en el Explorador",
            ["hi"] = "एक्सप्लोरर में दिखाएं",
        },
        // Windows 上是回收站，不是废纸篓。
        ["disk.card.move_button"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Move to Recycle Bin",
            ["zh-Hans"] = "移到回收站",
            ["fr"] = "Mettre à la corbeille",
            ["ja"] = "ゴミ箱に移動",
            ["de"] = "In den Papierkorb verschieben",
            ["es"] = "Mover a la Papelera de reciclaje",
            ["hi"] = "रीसायकल बिन में भेजें",
        },
        ["disk.card.moved_title"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Moved to Recycle Bin",
            ["zh-Hans"] = "已移到回收站",
            ["fr"] = "Déplacé dans la corbeille",
            ["ja"] = "ゴミ箱に移動しました",
            ["de"] = "In den Papierkorb verschoben",
            ["es"] = "Movido a la Papelera de reciclaje",
            ["hi"] = "रीसायकल बिन में भेजा गया",
        },
        ["disk.card.confirm_title"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Move to Recycle Bin?",
            ["zh-Hans"] = "移到回收站？",
            ["fr"] = "Mettre à la corbeille ?",
            ["ja"] = "ゴミ箱に移動しますか？",
            ["de"] = "In den Papierkorb verschieben?",
            ["es"] = "¿Mover a la Papelera de reciclaje?",
            ["hi"] = "रीसायकल बिन में भेजें?",
        },
        ["disk.card.warning"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Files go to the Recycle Bin via kanjo disk clean. Nothing is deleted permanently.",
            ["zh-Hans"] = "文件由 kanjo disk clean 移到回收站，不会永久删除。",
            ["fr"] = "Les fichiers vont à la corbeille via kanjo disk clean. Rien n'est supprimé définitivement.",
            ["ja"] = "ファイルは kanjo disk clean によってゴミ箱に移動されます。完全に削除されるものはありません。",
            ["de"] = "Dateien landen über kanjo disk clean im Papierkorb. Nichts wird dauerhaft gelöscht.",
            ["es"] = "Los archivos van a la Papelera de reciclaje mediante kanjo disk clean. No se elimina nada de forma permanente.",
            ["hi"] = "kanjo disk clean से फ़ाइलें रीसायकल बिन में जाती हैं। कुछ भी हमेशा के लिए नहीं हटता।",
        },
        ["disk.badge.reclaimable_help"] = new(StringComparer.Ordinal)
        {
            ["en"] = "The CLI can move this to the Recycle Bin. Numbers stay in the ledger after the files are gone.",
            ["zh-Hans"] = "CLI 可以把它移到回收站。文件清掉后，账本里的数字仍然保留。",
            ["fr"] = "La CLI peut le déplacer dans la corbeille. Les chiffres restent au registre après la suppression.",
            ["ja"] = "CLIでゴミ箱に移動できます。ファイルがなくなっても、数値は台帳に残ります。",
            ["de"] = "Das CLI kann dies in den Papierkorb verschieben. Die Zahlen bleiben im Ledger, nachdem die Dateien weg sind.",
            ["es"] = "La CLI puede mover esto a la Papelera de reciclaje. Las cifras permanecen en el historial una vez que los archivos desaparecen.",
            ["hi"] = "CLI इसे रीसायकल बिन में भेज सकता है। फ़ाइलें हटने के बाद भी आंकड़े लेजर में बने रहते हैं।",
        },
        ["disk.clean_help"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Runs kanjo disk clean --dry-run, then asks before moving files to the Recycle Bin.",
            ["zh-Hans"] = "先跑 kanjo disk clean --dry-run，确认后才把文件移到回收站。",
            ["fr"] = "Lance kanjo disk clean --dry-run, puis demande avant de déplacer les fichiers dans la corbeille.",
            ["ja"] = "kanjo disk clean --dry-run を実行し、ファイルをゴミ箱に移動する前に確認します。",
            ["de"] = "Führt kanjo disk clean --dry-run aus und fragt nach, bevor Dateien in den Papierkorb verschoben werden.",
            ["es"] = "Ejecuta kanjo disk clean --dry-run y pregunta antes de mover archivos a la Papelera de reciclaje.",
            ["hi"] = "पहले kanjo disk clean --dry-run चलाता है, फिर फ़ाइलें रीसायकल बिन में भेजने से पहले पूछता है।",
        },
        // Windows 上不经过 /bin/zsh，直接起子进程。
        ["settings.cli_note"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Runs as a subprocess and reads kanjo export JSON from stdout.",
            ["zh-Hans"] = "以子进程方式运行，从标准输出读取 kanjo export 的 JSON。",
            ["fr"] = "Exécuté comme sous-processus ; lit le JSON de kanjo export sur la sortie standard.",
            ["ja"] = "サブプロセスとして実行し、標準出力から kanjo export の JSON を読み取ります。",
            ["de"] = "Wird als Unterprozess ausgeführt und liest das JSON von kanjo export aus stdout.",
            ["es"] = "Se ejecuta como subproceso y lee el JSON de kanjo export desde stdout.",
            ["hi"] = "एक सबप्रोसेस के रूप में चलता है और stdout से kanjo export JSON पढ़ता है।",
        },
        // iCloud 同步是 Mac 独有的（Windows 版这一节只显示说明）。
        ["settings.icloud.windows_only"] = new(StringComparer.Ordinal)
        {
            ["en"] = "iCloud sync is Mac only. The Windows app skips the iPhone snapshot upload.",
            ["zh-Hans"] = "iCloud 同步是 Mac 专属功能，Windows 版不上传手机快照。",
            ["fr"] = "La synchronisation iCloud est réservée au Mac. L'application Windows n'envoie pas d'instantané iPhone.",
            ["ja"] = "iCloud同期はMac専用です。Windows版はiPhoneのスナップショットをアップロードしません。",
            ["de"] = "iCloud-Sync ist nur auf dem Mac verfügbar. Die Windows-App überspringt den Upload des iPhone-Snapshots.",
            ["es"] = "La sincronización con iCloud es solo para Mac. La app de Windows omite la subida de la instantánea del iPhone.",
            ["hi"] = "iCloud सिंक केवल Mac के लिए है। Windows ऐप iPhone स्नैपशॉट अपलोड नहीं करता।",
        },
        // 凭据存进 Windows 凭据管理器，不是 macOS Keychain。
        ["settings.family.token.prompt_message"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Paste the token provided by your family administrator. Stored securely in Windows Credential Manager.",
            ["zh-Hans"] = "粘贴家庭管理员提供的令牌。它安全地保存在 Windows 凭据管理器中。",
            ["fr"] = "Collez le jeton fourni par votre administrateur familial. Stocké dans le Gestionnaire d'identifiants Windows.",
            ["ja"] = "ファミリー管理者から渡されたトークンを貼り付けてください。Windows 資格情報マネージャーに安全に保存されます。",
            ["de"] = "Das vom Familienadministrator bereitgestellte Token einfügen. Wird sicher in der Windows-Anmeldeinformationsverwaltung gespeichert.",
            ["es"] = "Pega el token que te dio el administrador de tu familia. Se guarda de forma segura en el Administrador de credenciales de Windows.",
            ["hi"] = "अपने फ़ैमिली एडमिन का दिया टोकन पेस्ट करें। यह Windows Credential Manager में सुरक्षित रूप से रखा जाता है।",
        },
        ["settings.family.manager.desc"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Host on a home server, NAS, LAN/Tailscale machine, or VPS with Docker. Supports token sign-in out of the box, with optional Google sign-in and custom domain. Once deployed, you can switch back to \"Join a family\" to report this PC's usage as well.",
            ["zh-Hans"] = "可部署在家庭服务器、NAS、局域网/Tailscale 主机或装有 Docker 的 VPS 上，开箱支持令牌登录，也可按需配置 Google 登录与域名。部署完成后可以切回「加入家庭」上报这台电脑的用量。",
            ["fr"] = "Hébergez le serveur sur un serveur domestique, un NAS, une machine LAN/Tailscale ou un VPS avec Docker. Prend en charge la connexion par jeton d'emblée, avec connexion Google et domaine personnalisé en option. Une fois déployé, revenez à « Rejoindre une famille » pour rapporter l'usage de ce PC.",
            ["ja"] = "自宅サーバー、NAS、LAN/Tailscale 上のマシン、または Docker を導入した VPS でホストできます。トークンログインに標準で対応し、Google ログインとカスタムドメインも任意で設定できます。デプロイ後は「ファミリーに参加」に戻して、この PC の使用量も送信できます。",
            ["de"] = "Auf einem Heimserver, NAS, LAN-/Tailscale-Rechner oder VPS mit Docker hosten. Unterstützt Token-Anmeldung von Haus aus, optional auch Google-Anmeldung und eigene Domain. Nach dem Deployment können Sie zurück zu „Familie beitreten“ wechseln, um auch die Nutzung dieses PCs zu melden.",
            ["es"] = "Alójalo en un servidor doméstico, un NAS, un equipo de la LAN/Tailscale o un VPS con Docker. Admite inicio de sesión con token de serie, con inicio de sesión con Google y dominio personalizado opcionales. Una vez desplegado, puedes volver a «Unirse a una familia» para enviar también el uso de este PC.",
            ["hi"] = "होम सर्वर, NAS, LAN/Tailscale मशीन या Docker वाले VPS पर होस्ट करें। टोकन साइन-इन डिफ़ॉल्ट रूप से उपलब्ध है; Google साइन-इन और कस्टम डोमेन वैकल्पिक हैं। डिप्लॉय होने के बाद आप \"फ़ैमिली से जुड़ें\" पर लौटकर इस PC का उपयोग भी भेज सकते हैं।",
        },
        // 托盘菜单：只在更新已经下载完、可以立刻装上时出现（Mac 版没有更新界面）。
        ["update.restart_to_install"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Restart to update",
            ["zh-Hans"] = "重启以更新",
            ["fr"] = "Redémarrer pour mettre à jour",
            ["ja"] = "再起動して更新",
            ["de"] = "Neu starten und aktualisieren",
            ["es"] = "Reiniciar para actualizar",
            ["hi"] = "अपडेट के लिए रीस्टार्ट करें",
        },
        // 更新横幅（面板顶部）与设置页的 Updates 卡片。七种语言都在这一张表里，和其余 Windows 覆盖一致。
        ["update.section"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Updates",
            ["zh-Hans"] = "更新",
            ["fr"] = "Mises à jour",
            ["ja"] = "アップデート",
            ["de"] = "Updates",
            ["es"] = "Actualizaciones",
            ["hi"] = "अपडेट",
        },
        ["update.version_label"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Current version",
            ["zh-Hans"] = "当前版本",
            ["fr"] = "Version actuelle",
            ["ja"] = "現在のバージョン",
            ["de"] = "Aktuelle Version",
            ["es"] = "Versión actual",
            ["hi"] = "मौजूदा वर्शन",
        },
        ["update.check"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Check for updates",
            ["zh-Hans"] = "检查更新",
            ["fr"] = "Rechercher des mises à jour",
            ["ja"] = "アップデートを確認",
            ["de"] = "Nach Updates suchen",
            ["es"] = "Buscar actualizaciones",
            ["hi"] = "अपडेट जांचें",
        },
        ["update.checking"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Checking for updates…",
            ["zh-Hans"] = "正在检查更新…",
            ["fr"] = "Recherche de mises à jour…",
            ["ja"] = "アップデートを確認中…",
            ["de"] = "Suche nach Updates…",
            ["es"] = "Buscando actualizaciones…",
            ["hi"] = "अपडेट जांचे जा रहे हैं…",
        },
        ["update.downloading_button"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Downloading…",
            ["zh-Hans"] = "正在下载…",
            ["fr"] = "Téléchargement…",
            ["ja"] = "ダウンロード中…",
            ["de"] = "Wird heruntergeladen…",
            ["es"] = "Descargando…",
            ["hi"] = "डाउनलोड हो रहा है…",
        },
        ["update.up_to_date"] = new(StringComparer.Ordinal)
        {
            ["en"] = "You're up to date",
            ["zh-Hans"] = "已是最新版本",
            ["fr"] = "Vous êtes à jour",
            ["ja"] = "最新バージョンです",
            ["de"] = "Sie sind auf dem neuesten Stand",
            ["es"] = "Estás al día",
            ["hi"] = "आप नवीनतम वर्शन पर हैं",
        },
        ["update.downloading"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Downloading Kanjo %@… %d%%",
            ["zh-Hans"] = "正在下载 Kanjo %@… %d%%",
            ["fr"] = "Téléchargement de Kanjo %@… %d %%",
            ["ja"] = "Kanjo %@ をダウンロード中… %d%%",
            ["de"] = "Kanjo %@ wird heruntergeladen… %d %%",
            ["es"] = "Descargando Kanjo %@… %d%%",
            ["hi"] = "Kanjo %@ डाउनलोड हो रहा है… %d%%",
        },
        ["update.ready"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Kanjo %@ is ready",
            ["zh-Hans"] = "Kanjo %@ 已就绪",
            ["fr"] = "Kanjo %@ est prêt",
            ["ja"] = "Kanjo %@ の準備ができました",
            ["de"] = "Kanjo %@ ist bereit",
            ["es"] = "Kanjo %@ está listo",
            ["hi"] = "Kanjo %@ तैयार है",
        },
        ["update.ready_hint"] = new(StringComparer.Ordinal)
        {
            ["en"] = "The new version opens a few seconds after restarting.",
            ["zh-Hans"] = "重启后几秒内就会打开新版本。",
            ["fr"] = "La nouvelle version s'ouvre quelques secondes après le redémarrage.",
            ["ja"] = "再起動すると、数秒後に新しいバージョンが開きます。",
            ["de"] = "Die neue Version öffnet sich einige Sekunden nach dem Neustart.",
            ["es"] = "La nueva versión se abre unos segundos después de reiniciar.",
            ["hi"] = "रीस्टार्ट करने के कुछ सेकंड बाद नया वर्शन खुल जाएगा।",
        },
        ["update.failed"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't check for updates",
            ["zh-Hans"] = "检查更新失败",
            ["fr"] = "Impossible de rechercher des mises à jour",
            ["ja"] = "アップデートを確認できませんでした",
            ["de"] = "Updates konnten nicht geprüft werden",
            ["es"] = "No se pudieron buscar actualizaciones",
            ["hi"] = "अपडेट जांचे नहीं जा सके",
        },
        ["update.idle"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Updates are checked automatically in the background.",
            ["zh-Hans"] = "更新会在后台自动检查。",
            ["fr"] = "Les mises à jour sont recherchées automatiquement en arrière-plan.",
            ["ja"] = "アップデートはバックグラウンドで自動的に確認されます。",
            ["de"] = "Updates werden automatisch im Hintergrund geprüft.",
            ["es"] = "Las actualizaciones se buscan automáticamente en segundo plano.",
            ["hi"] = "अपडेट बैकग्राउंड में अपने आप जांचे जाते हैं।",
        },
        ["update.last_checked"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Last checked today at %@",
            ["zh-Hans"] = "上次检查：今天 %@",
            ["fr"] = "Dernière vérification aujourd'hui à %@",
            ["ja"] = "前回の確認：今日 %@",
            ["de"] = "Zuletzt geprüft: heute um %@",
            ["es"] = "Última comprobación: hoy a las %@",
            ["hi"] = "पिछली जांच: आज %@ पर",
        },
        ["update.never_checked"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Not checked yet",
            ["zh-Hans"] = "还没有检查过",
            ["fr"] = "Pas encore vérifié",
            ["ja"] = "まだ確認していません",
            ["de"] = "Noch nicht geprüft",
            ["es"] = "Aún no se ha comprobado",
            ["hi"] = "अभी तक नहीं जांचा",
        },
        ["update.not_installed"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Updates are only available in the installed version",
            ["zh-Hans"] = "只有安装版才能自动更新",
            ["fr"] = "Les mises à jour ne sont disponibles que dans la version installée",
            ["ja"] = "アップデートはインストール版でのみ利用できます",
            ["de"] = "Updates sind nur in der installierten Version verfügbar",
            ["es"] = "Las actualizaciones solo están disponibles en la versión instalada",
            ["hi"] = "अपडेट केवल इंस्टॉल किए गए वर्शन में उपलब्ध हैं",
        },
        ["update.dismiss"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Dismiss",
            ["zh-Hans"] = "关闭",
            ["fr"] = "Ignorer",
            ["ja"] = "閉じる",
            ["de"] = "Schließen",
            ["es"] = "Descartar",
            ["hi"] = "बंद करें",
        },
        // 外观（Windows 专有；Mac 版跟随系统，没有这一节）。
        ["settings.section.appearance"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Appearance",
            ["zh-Hans"] = "外观",
            ["fr"] = "Apparence",
            ["ja"] = "外観",
            ["de"] = "Erscheinungsbild",
            ["es"] = "Apariencia",
            ["hi"] = "दिखावट",
        },
        ["settings.appearance"] = new(StringComparer.Ordinal)
        {
            ["en"] = "App appearance",
            ["zh-Hans"] = "应用外观",
            ["fr"] = "Apparence de l'application",
            ["ja"] = "アプリの外観",
            ["de"] = "Erscheinungsbild der App",
            ["es"] = "Apariencia de la app",
            ["hi"] = "ऐप की दिखावट",
        },
        ["settings.appearance.note"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Applies to this Windows app only. The Mac app follows the system setting.",
            ["zh-Hans"] = "只影响 Windows 版；Mac 版跟随系统设置。",
            ["fr"] = "S'applique à l'application Windows uniquement. L'app Mac suit le réglage système.",
            ["ja"] = "この Windows アプリにのみ適用されます。Mac 版はシステム設定に従います。",
            ["de"] = "Gilt nur für diese Windows-App. Die Mac-App folgt der Systemeinstellung.",
            ["es"] = "Solo se aplica a esta app de Windows. La app de Mac sigue la configuración del sistema.",
            ["hi"] = "यह केवल इस Windows ऐप पर लागू होता है। Mac ऐप सिस्टम सेटिंग का पालन करता है।",
        },
        ["settings.appearance.dark"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Dark",
            ["zh-Hans"] = "深色",
            ["fr"] = "Sombre",
            ["ja"] = "ダーク",
            ["de"] = "Dunkel",
            ["es"] = "Oscuro",
            ["hi"] = "डार्क",
        },
        ["settings.appearance.light"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Light",
            ["zh-Hans"] = "浅色",
            ["fr"] = "Clair",
            ["ja"] = "ライト",
            ["de"] = "Hell",
            ["es"] = "Claro",
            ["hi"] = "लाइट",
        },
        ["settings.appearance.system"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Use system setting",
            ["zh-Hans"] = "跟随系统",
            ["fr"] = "Suivre le système",
            ["ja"] = "システム設定に従う",
            ["de"] = "Systemeinstellung verwenden",
            ["es"] = "Usar la configuración del sistema",
            ["hi"] = "सिस्टम सेटिंग का उपयोग करें",
        },
    };

    /// <summary>取覆盖文案；没有覆盖的 key 回退到 Mac 字符串表。</summary>
    public static string Tr(string key, params object?[] args) => TrL(null, key, args);

    /// <summary>取覆盖文案（显式指定语言，测试 / 截图用）。</summary>
    public static string TrL(string? language, string key, params object?[] args)
    {
        var lang = language ?? L10n.CurrentLanguage;
        if (Overrides.TryGetValue(key, out var table))
        {
            var format = table.TryGetValue(lang, out var localized)
                ? localized
                : table.GetValueOrDefault(L10n.DefaultLanguage, key);
            return args.Length == 0 ? format : L10n.Format(format, args);
        }
        return L10n.TrL(language, key, args);
    }

    /// <summary>某个 key 是否有 Windows 覆盖（测试用）。</summary>
    public static bool HasOverride(string key) => Overrides.ContainsKey(key);
}
