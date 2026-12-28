namespace Kanjo.Core;

/// <summary>
/// Windows 版独有的文案覆盖：只放 Mac 版字符串表里没有、或必须按平台改写的句子。
/// 其余全部走 Mac 的 Localizable.strings（不复制翻译）。
/// </summary>
public static class WindowsL10n
{
    private static readonly Dictionary<string, Dictionary<string, string>> Overrides = new(StringComparer.Ordinal)
    {
        // 意外退出时的提示（CrashReport）；Mac 上由系统显示，字符串表里没有。
        ["crash.message"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Kanjo ran into a problem and has to close. You can open it again from the Start menu.",
            ["zh-Hans"] = "Kanjo 遇到问题，需要关闭。可以从开始菜单重新打开。",
            ["fr"] = "Kanjo a rencontré un problème et doit se fermer. Vous pouvez le rouvrir depuis le menu Démarrer.",
            ["ja"] = "問題が発生したため、Kanjo を終了します。スタートメニューからもう一度開けます。",
            ["de"] = "Kanjo ist auf ein Problem gestoßen und muss beendet werden. Über das Startmenü lässt es sich wieder öffnen.",
            ["es"] = "Kanjo ha tenido un problema y debe cerrarse. Puedes volver a abrirlo desde el menú Inicio.",
            ["hi"] = "Kanjo में कोई समस्या आई और उसे बंद करना पड़ रहा है। आप इसे स्टार्ट मेन्यू से फिर खोल सकते हैं।",
        },
        ["crash.details"] = new(StringComparer.Ordinal)
        {
            ["en"] = "If you report this, please include this file:\n%@",
            ["zh-Hans"] = "反馈时请附上这个文件：\n%@",
            ["fr"] = "Si vous le signalez, joignez ce fichier :\n%@",
            ["ja"] = "報告する場合は、このファイルを添えてください：\n%@",
            ["de"] = "Wenn du das meldest, füge bitte diese Datei bei:\n%@",
            ["es"] = "Si lo comunicas, incluye este archivo:\n%@",
            ["hi"] = "रिपोर्ट करते समय कृपया यह फ़ाइल जोड़ें:\n%@",
        },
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
        // Mac 版保证「不会永久删除」；Windows 上进不了回收站的内容（太大、该盘没有回收站）由系统
        // 弹框询问是否永久删除（winsupport.py 的 FOF_WANTNUKEWARNING），所以不能照样保证。
        ["disk.card.warning"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Files go to the Recycle Bin via kanjo disk clean. If something can't be recycled, Windows asks before deleting it permanently.",
            ["zh-Hans"] = "文件由 kanjo disk clean 移到回收站。如有内容无法放入回收站，Windows 会先询问是否永久删除。",
            ["fr"] = "Les fichiers vont à la corbeille via kanjo disk clean. Si un élément ne peut pas y être placé, Windows demande avant de le supprimer définitivement.",
            ["ja"] = "ファイルは kanjo disk clean によってゴミ箱に移動されます。ゴミ箱に入れられないものは、Windows が完全に削除する前に確認します。",
            ["de"] = "Dateien landen über kanjo disk clean im Papierkorb. Passt etwas nicht in den Papierkorb, fragt Windows, bevor es dauerhaft gelöscht wird.",
            ["es"] = "Los archivos van a la Papelera de reciclaje mediante kanjo disk clean. Si algo no se puede reciclar, Windows pregunta antes de eliminarlo de forma permanente.",
            ["hi"] = "kanjo disk clean से फ़ाइलें रीसायकल बिन में जाती हैं। जो चीज़ रीसायकल बिन में नहीं जा सकती, उसे हमेशा के लिए हटाने से पहले Windows पूछता है।",
        },
        // 部分移动失败时的说明：Mac 的原文，「废纸篓」换成回收站。
        ["disk.block.explanation.move_failed"] = new(StringComparer.Ordinal)
        {
            ["en"] = "The file or folder could not be moved (for example it is in use). Anything already moved stays in the Recycle Bin; the rest was left as it is.",
            ["zh-Hans"] = "无法移动该文件或文件夹（例如正在被占用）。已经移走的仍在回收站里，其余保持原样。",
            ["fr"] = "Le fichier ou le dossier n'a pas pu être déplacé (par exemple s'il est utilisé). Ce qui a déjà été déplacé reste dans la corbeille ; le reste est inchangé.",
            ["ja"] = "ファイルまたはフォルダを移動できませんでした(使用中など)。すでに移動したものはゴミ箱に残り、それ以外はそのままです。",
            ["de"] = "Die Datei oder der Ordner konnte nicht verschoben werden (zum Beispiel weil sie in Gebrauch sind). Bereits Verschobenes bleibt im Papierkorb; der Rest blieb unverändert.",
            ["es"] = "No se pudo mover el archivo o la carpeta (por ejemplo, porque está en uso). Lo que ya se movió queda en la Papelera de reciclaje; el resto se dejó como estaba.",
            ["hi"] = "फ़ाइल या फ़ोल्डर हटाया नहीं जा सका (जैसे वह इस्तेमाल में है)। जो पहले हट चुका वह रीसायकल बिन में है; बाकी जैसा था वैसा छोड़ दिया गया।",
        },
        // 欢迎窗口：Mac 说的是菜单栏和「这台 Mac」。Windows 11 默认把新图标收在 ^ 里，要告诉人去哪找。
        ["welcome.title"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Kanjo is running in the system tray",
            ["zh-Hans"] = "Kanjo 已在系统托盘运行",
            ["fr"] = "Kanjo s’exécute dans la zone de notification",
            ["ja"] = "Kanjo はシステムトレイで実行中です",
            ["de"] = "Kanjo läuft im Infobereich",
            ["es"] = "Kanjo se ejecuta en la bandeja del sistema",
            ["hi"] = "Kanjo सिस्टम ट्रे में चल रहा है",
        },
        ["welcome.subtitle"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Look for it next to the clock, or behind the ^ arrow there. It reads logs on this PC only.",
            ["zh-Hans"] = "图标在时钟旁边，没看到就点那里的 ^ 箭头。只读取这台电脑上的日志。",
            ["fr"] = "Retrouvez-le à côté de l’horloge, ou derrière la flèche ^. Il lit uniquement les journaux de ce PC.",
            ["ja"] = "時計の横、またはその ^ の中にあります。このPCのログだけを読み込みます。",
            ["de"] = "Du findest es neben der Uhr oder hinter dem Pfeil ^. Es liest nur Protokolle auf diesem PC.",
            ["es"] = "Encuéntralo junto al reloj o tras la flecha ^. Solo lee registros en este PC.",
            ["hi"] = "इसे घड़ी के पास या वहाँ के ^ तीर के पीछे देखें। यह केवल इस PC पर मौजूद लॉग पढ़ता है।",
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
        // 可选中文字的右键菜单（Mac 的系统菜单自带「拷贝」）。
        ["common.copy"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Copy",
            ["zh-Hans"] = "复制",
            ["fr"] = "Copier",
            ["ja"] = "コピー",
            ["de"] = "Kopieren",
            ["es"] = "Copiar",
            ["hi"] = "कॉपी करें",
        },
        // Windows 上自定义命令经 cmd /c 执行（默认命令直接起内置 Python），不是 /bin/zsh。
        ["settings.cli_note"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Runs via cmd /c and reads kanjo export JSON from stdout.",
            ["zh-Hans"] = "通过 cmd /c 运行并从标准输出读取 kanjo export JSON。",
            ["fr"] = "S'exécute via cmd /c et lit le JSON de kanjo export sur stdout.",
            ["ja"] = "cmd /c 経由で実行し、標準出力から kanjo export の JSON を読み取ります。",
            ["de"] = "Wird über cmd /c ausgeführt und liest das JSON von kanjo export aus stdout.",
            ["es"] = "Se ejecuta con cmd /c y lee el JSON de kanjo export desde stdout.",
            ["hi"] = "cmd /c से चलता है और stdout से kanjo export JSON पढ़ता है।",
        },
        // 回收站，不是废纸篓。
        // WSL 是 Windows 才有的，Mac 的字符串表里没有。
        ["settings.wsl"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Include agents in WSL",
            ["zh-Hans"] = "统计 WSL 里的工具",
            ["fr"] = "Inclure les agents dans WSL",
            ["ja"] = "WSL 内のエージェントも集計",
            ["de"] = "Agenten in WSL einbeziehen",
            ["es"] = "Incluir los agentes en WSL",
            ["hi"] = "WSL के एजेंट शामिल करें",
        },
        ["settings.wsl_note"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Reads the logs of agents that run in Linux on this PC. A stopped WSL 2 system is not started; its usage counted so far stays.",
            ["zh-Hans"] = "读取在这台电脑的 Linux 里运行的工具的日志。不会启动已停止的 WSL 2 系统，之前统计的用量会保留。",
            ["fr"] = "Lit les journaux des agents exécutés sous Linux sur ce PC. Un système WSL 2 arrêté n'est pas démarré ; l'utilisation déjà comptée est conservée.",
            ["ja"] = "この PC の Linux で動くエージェントのログを読み取ります。停止中の WSL 2 は起動せず、集計済みの使用量はそのまま残ります。",
            ["de"] = "Liest die Protokolle von Agenten, die auf diesem PC unter Linux laufen. Ein angehaltenes WSL-2-System wird nicht gestartet; die bisher gezählte Nutzung bleibt erhalten.",
            ["es"] = "Lee los registros de los agentes que se ejecutan en Linux en este PC. No se inicia un sistema WSL 2 detenido; el uso ya contado se conserva.",
            ["hi"] = "इस PC के Linux में चलने वाले एजेंट के लॉग पढ़ता है। रुका हुआ WSL 2 सिस्टम शुरू नहीं किया जाता; अब तक गिना गया उपयोग बना रहता है।",
        },
        ["settings.disk_command_help"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Derived from the command above by replacing export with disk --json. Cleanup runs disk clean and moves files to the Recycle Bin.",
            ["zh-Hans"] = "由上面的命令把 export 换成 disk --json 得到。清理时运行 disk clean，把文件移到回收站。",
            ["fr"] = "Dérivée de la commande ci-dessus en remplaçant export par disk --json. Le nettoyage lance disk clean et déplace les fichiers dans la corbeille.",
            ["ja"] = "上のコマンドの export を disk --json に置き換えたものです。クリーンアップは disk clean を実行し、ファイルをゴミ箱に移動します。",
            ["de"] = "Aus dem obigen Befehl abgeleitet, indem export durch disk --json ersetzt wird. Die Bereinigung führt disk clean aus und verschiebt Dateien in den Papierkorb.",
            ["es"] = "Derivado del comando anterior cambiando export por disk --json. La limpieza ejecuta disk clean y mueve los archivos a la Papelera de reciclaje.",
            ["hi"] = "ऊपर के कमांड में export को disk --json से बदलकर बनाया गया। सफ़ाई disk clean चलाती है और फ़ाइलें रीसायकल बिन में भेजती है।",
        },
        // 成员名示例：这里是台 PC。
        ["settings.family.member_label_placeholder"] = new(StringComparer.Ordinal)
        {
            ["en"] = "e.g. Alice (PC)",
            ["zh-Hans"] = "例如：Alice (PC)",
            ["fr"] = "ex. Alice (PC)",
            ["ja"] = "例：Alice (PC)",
            ["de"] = "z. B. Alice (PC)",
            ["es"] = "p. ej., Alicia (PC)",
            ["hi"] = "जैसे Alice (PC)",
        },
        // 托盘图标旁放不下文字：Mac 的「菜单栏」设置在 Windows 上作用于托盘图标的悬停提示，标签要说清楚。
        ["settings.menu_bar_shows"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Tray tooltip shows",
            ["zh-Hans"] = "托盘提示显示",
            ["fr"] = "L'info-bulle de l'icône affiche",
            ["ja"] = "トレイのツールチップの表示内容",
            ["de"] = "Tray-Tooltip zeigt",
            ["es"] = "La información de la bandeja muestra",
            ["hi"] = "ट्रे टूलटिप में दिखाएं",
        },
        ["settings.show_menu_bar_cost"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Show total cost in tray tooltip",
            ["zh-Hans"] = "在托盘提示中显示总花费",
            ["fr"] = "Afficher le coût total dans l'info-bulle de l'icône",
            ["ja"] = "トレイのツールチップに合計コストを表示",
            ["de"] = "Gesamtkosten im Tray-Tooltip anzeigen",
            ["es"] = "Mostrar el costo total en la información de la bandeja",
            ["hi"] = "ट्रे टूलटिप में कुल खर्च दिखाएं",
        },
        ["settings.show_menu_bar_tokens"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Show tokens in tray tooltip",
            ["zh-Hans"] = "在托盘提示中显示 Token 用量",
            ["fr"] = "Afficher les jetons dans l'info-bulle de l'icône",
            ["ja"] = "トレイのツールチップにトークンを表示",
            ["de"] = "Token im Tray-Tooltip anzeigen",
            ["es"] = "Mostrar tokens en la información de la bandeja",
            ["hi"] = "ट्रे टूलटिप में टोकन दिखाएं",
        },
        ["settings.show_menu_bar_range"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Show time range in tray tooltip",
            ["zh-Hans"] = "在托盘提示中显示时间范围",
            ["fr"] = "Afficher la période dans l'info-bulle de l'icône",
            ["ja"] = "トレイのツールチップに期間を表示",
            ["de"] = "Zeitraum im Tray-Tooltip anzeigen",
            ["es"] = "Mostrar el rango de tiempo en la información de la bandeja",
            ["hi"] = "ट्रे टूलटिप में समय रेंज दिखाएं",
        },
        // iCloud 同步：Windows 走 CloudKit Web Services。没有 API token 的构建说的不是 Mac 的「没签名」。
        ["settings.sync.status.not_configured"] = new(StringComparer.Ordinal)
        {
            ["en"] = "iCloud sync needs a CloudKit API token, and this build has none.",
            ["zh-Hans"] = "iCloud 同步需要 CloudKit API 令牌，此构建里没有。",
            ["fr"] = "La synchronisation iCloud nécessite un jeton d'API CloudKit, absent de cette version.",
            ["ja"] = "iCloud同期にはCloudKit APIトークンが必要ですが、このビルドにはありません。",
            ["de"] = "Für den iCloud-Sync ist ein CloudKit-API-Token nötig, das diesem Build fehlt.",
            ["es"] = "La sincronización con iCloud necesita un token de la API de CloudKit y esta compilación no lo tiene.",
            ["hi"] = "iCloud सिंक के लिए CloudKit API टोकन चाहिए, जो इस बिल्ड में नहीं है।",
        },
        // Mac 的原文，只把「这台 Mac」换成「这台 PC」。
        ["settings.sync.account_help"] = new(StringComparer.Ordinal)
        {
            ["en"] = "A short code for the iCloud account this PC syncs to. The iPhone app shows the same code when it uses the same Apple ID.",
            ["zh-Hans"] = "这台 PC 同步所用 iCloud 账户的识别码。iPhone 上登录同一个 Apple ID 时会显示相同的码。",
            ["fr"] = "Code court du compte iCloud utilisé par ce PC. L’app iPhone affiche le même code avec le même identifiant Apple.",
            ["ja"] = "このPCの同期先iCloudアカウントを示す短いコードです。iPhoneアプリで同じApple IDを使っていれば、同じコードが表示されます。",
            ["de"] = "Ein kurzer Code für das iCloud-Konto, mit dem dieser PC synchronisiert. Die iPhone-App zeigt denselben Code, wenn sie dieselbe Apple-ID verwendet.",
            ["es"] = "Un código corto de la cuenta de iCloud con la que se sincroniza este PC. La app del iPhone muestra el mismo código si usa el mismo Apple ID.",
            ["hi"] = "इस PC जिस iCloud अकाउंट में सिंक करता है, उसका छोटा कोड। उसी Apple ID पर iPhone ऐप में भी यही कोड दिखता है।",
        },
        // 以下是 Windows 独有的登录 / 确认 / 退出（Mac 用系统里登录的账户，没有这些）。
        ["settings.sync.status.confirm"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Waiting for you to confirm the account",
            ["zh-Hans"] = "等待你确认账户",
            ["fr"] = "En attente de la confirmation du compte",
            ["ja"] = "アカウントの確認を待っています",
            ["de"] = "Warten auf die Bestätigung des Kontos",
            ["es"] = "Esperando a que confirmes la cuenta",
            ["hi"] = "अकाउंट की पुष्टि का इंतज़ार है",
        },
        ["settings.sync.confirm_prompt"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Compare the account code with the one Kanjo shows on your iPhone. Nothing is uploaded until you confirm it.",
            ["zh-Hans"] = "请把账户识别码和 iPhone 上 Kanjo 显示的对一下。确认之前不会上传任何内容。",
            ["fr"] = "Comparez le code du compte avec celui que Kanjo affiche sur votre iPhone. Rien n'est envoyé tant que vous n'avez pas confirmé.",
            ["ja"] = "アカウントコードを、iPhoneのKanjoに表示されるコードと見比べてください。確認するまで何もアップロードされません。",
            ["de"] = "Vergleiche den Kontocode mit dem, den Kanjo auf deinem iPhone anzeigt. Vor der Bestätigung wird nichts hochgeladen.",
            ["es"] = "Compara el código de la cuenta con el que muestra Kanjo en tu iPhone. No se sube nada hasta que lo confirmes.",
            ["hi"] = "अकाउंट कोड को iPhone पर Kanjo में दिखने वाले कोड से मिलाएं। पुष्टि करने तक कुछ भी अपलोड नहीं होता।",
        },
        ["settings.sync.confirm"] = new(StringComparer.Ordinal)
        {
            ["en"] = "This is my account",
            ["zh-Hans"] = "确认是我的账户",
            ["fr"] = "C'est bien mon compte",
            ["ja"] = "自分のアカウントです",
            ["de"] = "Das ist mein Konto",
            ["es"] = "Es mi cuenta",
            ["hi"] = "यह मेरा अकाउंट है",
        },
        ["settings.sync.code_unavailable"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't read the account code yet.",
            ["zh-Hans"] = "暂时取不到账户识别码。",
            ["fr"] = "Impossible de lire le code du compte pour le moment.",
            ["ja"] = "アカウントコードをまだ取得できません。",
            ["de"] = "Der Kontocode konnte noch nicht gelesen werden.",
            ["es"] = "Todavía no se ha podido leer el código de la cuenta.",
            ["hi"] = "अभी अकाउंट कोड नहीं पढ़ा जा सका।",
        },
        ["settings.sync.sign_in"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Sign in to iCloud…",
            ["zh-Hans"] = "登录 iCloud…",
            ["fr"] = "Se connecter à iCloud…",
            ["ja"] = "iCloudにサインイン…",
            ["de"] = "Bei iCloud anmelden…",
            ["es"] = "Iniciar sesión en iCloud…",
            ["hi"] = "iCloud में साइन इन करें…",
        },
        ["settings.sync.sign_in_hint"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Opens Apple's sign-in page in your browser. Tick \"Keep me signed in\" there, or the sign-in expires after about 30 minutes.",
            ["zh-Hans"] = "会在浏览器里打开 Apple 的登录页。请在页面上勾选「保持登录状态」，否则约 30 分钟后登录就会失效。",
            ["fr"] = "Ouvre la page de connexion d'Apple dans votre navigateur. Cochez-y « Rester connecté », sinon la connexion expire au bout d'environ 30 minutes.",
            ["ja"] = "ブラウザでAppleのサインインページを開きます。「サインインしたままにする」にチェックを入れないと、約30分でサインインが切れます。",
            ["de"] = "Öffnet Apples Anmeldeseite im Browser. Dort „Angemeldet bleiben“ ankreuzen, sonst läuft die Anmeldung nach etwa 30 Minuten ab.",
            ["es"] = "Abre la página de inicio de sesión de Apple en el navegador. Marca allí «Mantener la sesión iniciada»; si no, la sesión caduca a los 30 minutos aproximadamente.",
            ["hi"] = "ब्राउज़र में Apple का साइन-इन पेज खुलता है। वहाँ \"मुझे साइन इन रखें\" चुनें, नहीं तो लगभग 30 मिनट में साइन-इन खत्म हो जाता है।",
        },
        ["settings.sync.sign_in_pending"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Finish signing in in your browser.",
            ["zh-Hans"] = "请在浏览器里完成登录。",
            ["fr"] = "Terminez la connexion dans votre navigateur.",
            ["ja"] = "ブラウザでサインインを完了してください。",
            ["de"] = "Schließe die Anmeldung im Browser ab.",
            ["es"] = "Termina de iniciar sesión en el navegador.",
            ["hi"] = "ब्राउज़र में साइन-इन पूरा करें।",
        },
        ["settings.sync.sign_in_failed"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't get Apple's sign-in page: %@",
            ["zh-Hans"] = "拿不到 Apple 的登录页：%@",
            ["fr"] = "Impossible d'obtenir la page de connexion d'Apple : %@",
            ["ja"] = "Appleのサインインページを取得できません：%@",
            ["de"] = "Apples Anmeldeseite konnte nicht abgerufen werden: %@",
            ["es"] = "No se pudo obtener la página de inicio de sesión de Apple: %@",
            ["hi"] = "Apple का साइन-इन पेज नहीं मिल सका: %@",
        },
        ["settings.sync.sign_in_no_link"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't register the sign-in link on this PC.",
            ["zh-Hans"] = "无法在这台 PC 上注册登录回调链接。",
            ["fr"] = "Impossible d'enregistrer le lien de connexion sur ce PC.",
            ["ja"] = "このPCにサインイン用のリンクを登録できませんでした。",
            ["de"] = "Der Anmeldelink konnte auf diesem PC nicht registriert werden.",
            ["es"] = "No se pudo registrar el enlace de inicio de sesión en este PC.",
            ["hi"] = "इस PC पर साइन-इन लिंक रजिस्टर नहीं हो सका।",
        },
        ["settings.sync.sign_in_no_browser"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't open a browser.",
            ["zh-Hans"] = "无法打开浏览器。",
            ["fr"] = "Impossible d'ouvrir un navigateur.",
            ["ja"] = "ブラウザを開けませんでした。",
            ["de"] = "Es konnte kein Browser geöffnet werden.",
            ["es"] = "No se pudo abrir el navegador.",
            ["hi"] = "ब्राउज़र नहीं खुल सका।",
        },
        ["settings.sync.sign_in_conflict"] = new(StringComparer.Ordinal)
        {
            ["en"] = "A second, different sign-in reply arrived, so Kanjo can't tell which one is yours. It has signed out; please sign in again.",
            ["zh-Hans"] = "又收到一条不一样的登录回复，Kanjo 无法判断哪一条是你的，已经退出登录。请重新登录。",
            ["fr"] = "Une seconde réponse de connexion, différente, est arrivée : Kanjo ne peut pas savoir laquelle est la vôtre. Il s'est déconnecté ; reconnectez-vous.",
            ["ja"] = "内容の異なるサインイン応答がもう一つ届き、どちらがご本人のものか判別できないため、サインアウトしました。もう一度サインインしてください。",
            ["de"] = "Es kam eine zweite, abweichende Anmeldeantwort an, und Kanjo kann nicht erkennen, welche von dir stammt. Kanjo hat sich abgemeldet; bitte melde dich erneut an.",
            ["es"] = "Ha llegado una segunda respuesta de inicio de sesión distinta y Kanjo no puede saber cuál es la tuya. Se ha cerrado la sesión; vuelve a iniciarla.",
            ["hi"] = "एक दूसरा, अलग साइन-इन जवाब आया, इसलिए Kanjo तय नहीं कर सकता कि आपका कौन सा है। साइन आउट कर दिया गया है; कृपया दोबारा साइन इन करें।",
        },
        ["settings.sync.sign_out"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Sign out of iCloud",
            ["zh-Hans"] = "退出 iCloud",
            ["fr"] = "Se déconnecter d'iCloud",
            ["ja"] = "iCloudからサインアウト",
            ["de"] = "Von iCloud abmelden",
            ["es"] = "Cerrar sesión de iCloud",
            ["hi"] = "iCloud से साइन आउट करें",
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
        // Mac 的原文，只把「这台 Mac」换成「这台 PC」。
        ["settings.family.manager.desc"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Host the family server with Docker on a VPS, home server, or LAN machine — supports Google login, token login, or trusted intranet mode (no Cloudflare or Firebase required). Once deployed, you can switch back to \"Join a family\" to report this PC's usage as well.",
            ["zh-Hans"] = "使用 Docker 在 VPS、家用服务器或局域网机器上部署家庭服务器，支持 Google 登录、令牌登录或可信内网模式（无需 Cloudflare 或 Firebase）。部署完成后，你也可以切换回「加入家庭」将本机的用量一同上报。",
            ["fr"] = "Hébergez le serveur familial avec Docker sur un VPS, un serveur domestique ou un réseau local — compatible avec la connexion Google, par jeton ou en mode intranet de confiance (sans Cloudflare ni Firebase requis). Une fois déployé, vous pouvez revenir sur « Rejoindre une famille » pour rapporter également l'utilisation de ce PC.",
            ["ja"] = "Dockerを使って、VPS、自宅サーバー、LAN内のマシンにファミリーサーバーを構築します。Googleログイン、トークンログイン、信頼できるイントラネットモードに対応(CloudflareやFirebaseは不要)。デプロイ後は「ファミリーに参加」に切り替えて、このPCの使用量も送信できます。",
            ["de"] = "Den Familienserver mit Docker auf einem VPS, Heimserver oder LAN-Rechner betreiben — unterstützt Google-Login, Token-Login oder den Modus für vertrauenswürdige Intranets (ohne Cloudflare oder Firebase). Nach dem Deployment kann wieder auf „Familie beitreten“ umgestellt werden, um auch die Nutzung dieses PCs zu melden.",
            ["es"] = "Aloja el servidor familiar con Docker en un VPS, un servidor doméstico o un equipo de la red local; admite inicio de sesión con Google, con token o modo de intranet de confianza (sin necesidad de Cloudflare ni Firebase). Una vez desplegado, puedes volver a «Unirse a una familia» para enviar también el uso de este PC.",
            ["hi"] = "फ़ैमिली सर्वर को VPS, होम सर्वर या LAN मशीन पर Docker से होस्ट करें — Google लॉगिन, टोकन लॉगिन या भरोसेमंद इंट्रानेट मोड सपोर्ट करता है (Cloudflare या Firebase की ज़रूरत नहीं)। डिप्लॉय होने के बाद आप \"फ़ैमिली से जुड़ें\" पर लौटकर इस PC का उपयोग भी भेज सकते हैं।",
        },
        // 托盘右键菜单的第一项（Mac 没有右键菜单）：菜单里无处可「返回」，不能借返回按钮的文字。
        ["tray.open_overview"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Open overview",
            ["zh-Hans"] = "打开总览",
            ["fr"] = "Ouvrir l'aperçu",
            ["ja"] = "概要を開く",
            ["de"] = "Übersicht öffnen",
            ["es"] = "Abrir resumen",
            ["hi"] = "ओवरव्यू खोलें",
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
        ["update.release_notes"] = new(StringComparer.Ordinal)
        {
            ["en"] = "View release notes",
            ["zh-Hans"] = "查看发布说明",
            ["fr"] = "Voir les notes de version",
            ["ja"] = "リリースノートを表示",
            ["de"] = "Versionshinweise anzeigen",
            ["es"] = "Ver las notas de la versión",
            ["hi"] = "रिलीज़ नोट्स देखें",
        },
        ["update.install_failed"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't install the update",
            ["zh-Hans"] = "无法安装更新",
            ["fr"] = "Impossible d'installer la mise à jour",
            ["ja"] = "アップデートをインストールできませんでした",
            ["de"] = "Das Update konnte nicht installiert werden",
            ["es"] = "No se pudo instalar la actualización",
            ["hi"] = "अपडेट इंस्टॉल नहीं हो सका",
        },
        // Mac 上点「Update」打开 Sparkle 窗口；Windows 上没有那个窗口，点了就下载安装。
        ["menu.update.help"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Downloads the update, installs it and relaunches Kanjo.",
            ["zh-Hans"] = "下载并安装更新，然后重新启动 Kanjo。",
            ["fr"] = "Télécharge la mise à jour, l'installe et relance Kanjo.",
            ["ja"] = "アップデートをダウンロードしてインストールし、Kanjo を再起動します。",
            ["de"] = "Lädt das Update herunter, installiert es und startet Kanjo neu.",
            ["es"] = "Descarga la actualización, la instala y reinicia Kanjo.",
            ["hi"] = "अपडेट डाउनलोड करके इंस्टॉल करता है और Kanjo को फिर से लॉन्च करता है।",
        },
        // Claude 桌面版的用量记录没有重置时间（Mac 版走 Keychain 实时接口，没有这种情况）。
        ["overview.quota.observed"] = new(StringComparer.Ordinal)
        {
            ["en"] = "As of %@",
            ["zh-Hans"] = "截至 %@",
            ["fr"] = "Relevé : %@",
            ["ja"] = "%@ 時点",
            ["de"] = "Stand: %@",
            ["es"] = "Dato de: %@",
            ["hi"] = "%@ तक",
        },
        // Windows 结束别的控制台进程只能直接终止（Mac 是请它退出）：按钮和说明照实写。
        ["overview.agy.quit_confirm_quit"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Force quit all and switch",
            ["zh-Hans"] = "强制结束全部并切换",
            ["fr"] = "Tout forcer à quitter et basculer",
            ["ja"] = "すべて強制終了して切り替え",
            ["de"] = "Alle sofort beenden und wechseln",
            ["es"] = "Forzar el cierre de todas y cambiar",
            ["hi"] = "सब ज़बरदस्ती बंद करें और बदलें",
        },
        ["overview.agy.quit_confirm_body"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Running agy sessions write their old login back at their next token refresh. Windows cannot ask them to exit: they are terminated at once and any reply in progress is lost. Reopen them afterwards to use the new account.",
            ["zh-Hans"] = "正在运行的 agy 会在下次刷新时把旧账号写回去。Windows 无法让它们正常退出，只能立即终止，正在生成的回复会丢失。之后重新打开即是新账号。",
            ["fr"] = "Les sessions agy en cours réécrivent leur ancien compte à leur prochain rafraîchissement. Windows ne peut pas leur demander de quitter : elles sont arrêtées immédiatement et toute réponse en cours est perdue. Rouvrez-les ensuite pour utiliser le nouveau compte.",
            ["ja"] = "実行中の agy セッションは、次回のトークン更新時に古いログイン情報を書き戻します。Windows では終了を依頼できないため、ただちに強制終了され、生成中の応答は失われます。新しいアカウントを使うには、あとで開き直してください。",
            ["de"] = "Laufende agy-Sessions schreiben bei der nächsten Token-Erneuerung ihr altes Login zurück. Windows kann sie nicht zum Beenden auffordern: Sie werden sofort abgebrochen, eine laufende Antwort geht verloren. Danach neu öffnen, um das neue Konto zu verwenden.",
            ["es"] = "Las sesiones de agy en ejecución vuelven a escribir su inicio de sesión anterior en su próxima renovación de token. Windows no puede pedirles que se cierren: se terminan de inmediato y se pierde la respuesta en curso. Vuelve a abrirlas después para usar la cuenta nueva.",
            ["hi"] = "चल रहे agy सेशन अगले टोकन रिफ्रेश पर अपना पुराना लॉगिन वापस लिख देते हैं। Windows उन्हें बंद होने के लिए नहीं कह सकता: वे तुरंत समाप्त कर दिए जाते हैं और बन रहा जवाब खो जाता है। नया अकाउंट इस्तेमाल करने के लिए बाद में उन्हें दोबारा खोलें।",
        },
        // 下面两句只在进程列表读不到时出现：不知道有没有 agy 在跑，就不提供「全部结束」。
        ["overview.agy.count_unknown_title"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't check whether agy is running",
            ["zh-Hans"] = "无法确认 agy 是否在运行",
            ["fr"] = "Impossible de vérifier si agy est en cours d'exécution",
            ["ja"] = "agy が実行中かどうか確認できませんでした",
            ["de"] = "Es konnte nicht geprüft werden, ob agy läuft",
            ["es"] = "No se pudo comprobar si agy se está ejecutando",
            ["hi"] = "पता नहीं चल सका कि agy चल रहा है या नहीं",
        },
        ["overview.agy.count_unknown_body"] = new(StringComparer.Ordinal)
        {
            ["en"] = "A running agy session writes its old login back at its next token refresh. Close agy yourself before switching.",
            ["zh-Hans"] = "正在运行的 agy 会在下次刷新时把旧账号写回去。请先自行关闭 agy 再切换。",
            ["fr"] = "Une session agy en cours réécrit son ancien compte à son prochain rafraîchissement. Fermez agy vous-même avant de basculer.",
            ["ja"] = "実行中の agy セッションは、次回のトークン更新時に古いログイン情報を書き戻します。切り替える前に agy を終了してください。",
            ["de"] = "Eine laufende agy-Session schreibt bei der nächsten Token-Erneuerung ihr altes Login zurück. Beenden Sie agy vor dem Wechsel selbst.",
            ["es"] = "Una sesión de agy en ejecución vuelve a escribir su inicio de sesión anterior en su próxima renovación de token. Cierra agy tú mismo antes de cambiar.",
            ["hi"] = "चल रहा agy सेशन अगले टोकन रिफ्रेश पर अपना पुराना लॉगिन वापस लिख देता है। बदलने से पहले agy खुद बंद करें।",
        },
        // CLI 在 Windows 上才有的几种拒绝（Mac 字符串表里没有）。
        ["overview.agy.unsupported_storage"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Kanjo can't switch the login storage this agy uses; nothing was changed",
            ["zh-Hans"] = "这个版本的 agy 使用的登录存储方式 Kanjo 无法切换，未做任何更改",
            ["fr"] = "Kanjo ne peut pas basculer le stockage des identifiants utilisé par cet agy ; rien n'a été modifié",
            ["ja"] = "この agy が使うログイン保存方式は Kanjo では切り替えられません。何も変更していません",
            ["de"] = "Kanjo kann den von diesem agy verwendeten Login-Speicher nicht wechseln; nichts wurde geändert",
            ["es"] = "Kanjo no puede cambiar el almacenamiento de inicio de sesión que usa este agy; no se ha cambiado nada",
            ["hi"] = "यह agy जिस तरह लॉगिन सहेजता है, Kanjo उसे बदल नहीं सकता; कुछ नहीं बदला गया",
        },
        ["overview.agy.unrecognized_login"] = new(StringComparer.Ordinal)
        {
            ["en"] = "The stored agy login is in a format Kanjo doesn't recognize; nothing was changed",
            ["zh-Hans"] = "保存的 agy 登录信息格式无法识别，未做任何更改",
            ["fr"] = "L'identifiant agy enregistré a un format que Kanjo ne reconnaît pas ; rien n'a été modifié",
            ["ja"] = "保存されている agy のログイン情報の形式を認識できません。何も変更していません",
            ["de"] = "Das gespeicherte agy-Login hat ein unbekanntes Format; nichts wurde geändert",
            ["es"] = "El inicio de sesión de agy guardado tiene un formato que Kanjo no reconoce; no se ha cambiado nada",
            ["hi"] = "सहेजा गया agy लॉगिन ऐसे फ़ॉर्मेट में है जिसे Kanjo नहीं पहचानता; कुछ नहीं बदला गया",
        },
        ["overview.agy.login_too_large"] = new(StringComparer.Ordinal)
        {
            ["en"] = "The login is too large for Windows Credential Manager; nothing was changed",
            ["zh-Hans"] = "登录信息超出 Windows 凭据管理器的大小上限，未做任何更改",
            ["fr"] = "L'identifiant est trop volumineux pour le Gestionnaire d'identification Windows ; rien n'a été modifié",
            ["ja"] = "ログイン情報が大きすぎて Windows 資格情報マネージャーに保存できません。何も変更していません",
            ["de"] = "Das Login ist zu groß für die Windows-Anmeldeinformationsverwaltung; nichts wurde geändert",
            ["es"] = "El inicio de sesión es demasiado grande para el Administrador de credenciales de Windows; no se ha cambiado nada",
            ["hi"] = "लॉगिन Windows क्रेडेंशियल मैनेजर के लिए बहुत बड़ा है; कुछ नहीं बदला गया",
        },
        // 写入中途的凭据错误也走这个代码，所以不说「未做任何更改」。
        ["overview.agy.credential_error"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Windows Credential Manager returned an error; check which account agy uses",
            ["zh-Hans"] = "Windows 凭据管理器出错，请确认 agy 当前使用的账号",
            ["fr"] = "Le Gestionnaire d'identification Windows a renvoyé une erreur ; vérifiez le compte utilisé par agy",
            ["ja"] = "Windows 資格情報マネージャーでエラーが発生しました。agy が使用中のアカウントを確認してください",
            ["de"] = "Die Windows-Anmeldeinformationsverwaltung meldet einen Fehler; prüfen Sie, welches Konto agy verwendet",
            ["es"] = "El Administrador de credenciales de Windows ha devuelto un error; comprueba qué cuenta usa agy",
            ["hi"] = "Windows क्रेडेंशियल मैनेजर में त्रुटि हुई; जाँचें कि agy कौन सा अकाउंट इस्तेमाल कर रहा है",
        },
        ["overview.agy.agy_list_unavailable"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Couldn't list running processes; nothing was changed",
            ["zh-Hans"] = "无法读取正在运行的进程列表，未做任何更改",
            ["fr"] = "Impossible de lister les processus en cours ; rien n'a été modifié",
            ["ja"] = "実行中のプロセスを一覧できませんでした。何も変更していません",
            ["de"] = "Laufende Prozesse konnten nicht aufgelistet werden; nichts wurde geändert",
            ["es"] = "No se pudieron listar los procesos en ejecución; no se ha cambiado nada",
            ["hi"] = "चल रही प्रक्रियाओं की सूची नहीं मिल सकी; कुछ नहीं बदला गया",
        },
        // Windows 是直接结束进程：有些已经结束了、有些没退出时，不能说「什么都没改」。
        ["overview.agy.partly_ended"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Some agy sessions were ended, but others did not quit; the account was not switched",
            ["zh-Hans"] = "部分 agy 会话已被结束，但还有会话没能退出；账户没有切换",
            ["fr"] = "Certaines sessions agy ont été arrêtées, mais d'autres ne se sont pas fermées ; le compte n'a pas été changé",
            ["ja"] = "一部の agy セッションは終了させましたが、終了しないセッションがあります。アカウントは切り替えていません",
            ["de"] = "Einige agy-Sessions wurden beendet, andere nicht; das Konto wurde nicht gewechselt",
            ["es"] = "Se cerraron algunas sesiones de agy, pero otras no; no se ha cambiado de cuenta",
            ["hi"] = "कुछ agy सेशन समाप्त कर दिए गए, पर बाकी बंद नहीं हुए; अकाउंट नहीं बदला गया",
        },
        // 额度卡的账号列表：切换默认关闭（见 AgyAccountSwitcher.EnableVariable），关着时直说，不放假按钮。
        ["overview.agy.switch_mac_only"] = new(StringComparer.Ordinal)
        {
            ["en"] = "Switching accounts is only available on macOS.",
            ["zh-Hans"] = "切换账号目前仅支持 macOS。",
            ["fr"] = "Le changement de compte n'est disponible que sur macOS.",
            ["ja"] = "アカウントの切り替えは macOS でのみ利用できます。",
            ["de"] = "Der Kontowechsel ist nur unter macOS verfügbar.",
            ["es"] = "El cambio de cuenta solo está disponible en macOS.",
            ["hi"] = "खाता बदलना केवल macOS पर उपलब्ध है।",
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
