# Kanjo iOS — App Store 提交资料

iOS 版是 Mac 版 Kanjo 的只读配套 App：Mac 上的 Kanjo 把用量快照写进用户自己的 iCloud 私有库，
iPhone 读出来展示。这份文档收集提交 App Store 需要填写的内容和上架前的检查清单。

## 1. 上架前检查清单

- [ ] **CloudKit 结构部署到生产环境**：CloudKit Console → 容器 `iCloud.com.lanshuagent.kanjo` →
      Schema → Deploy Schema Changes，把开发环境的 `Snapshot` 记录类型部署到 Production。
      不做这一步，TestFlight 和正式版都读不到 Mac 上传的数据。
- [ ] **用正式环境的 Mac 版验证一次**：Mac 版用 Developer ID 正式签名（entitlements 为 Production），
      打开 iCloud 同步，确认 TestFlight 版 iPhone 能读到快照。
- [ ] **隐私政策页已上线**：<https://cv.paytonpei.top/kanjo/privacy> 能打开。
- [ ] **截图**：iPhone 6.9 英寸（1320 × 2868 或 1290 × 2796），至少 3 张。用「Preview Sample Data」示例数据截图，
      不要露出自己的真实项目名。建议：总览、项目详情、按模型。
- [ ] **名称可用**：在 App Store Connect 新建 App 时确认「Kanjo」没有被占用；被占用就用备选名（见下文）。
- [ ] **版本号**：`ios/project.yml` 的 `MARKETING_VERSION` / `CURRENT_PROJECT_VERSION`，每次上传构建号要递增。
- [ ] **Kanjo Pro 付费墙**：带付费墙的构建号必须 `>= ProEntitlement.firstPaywallBuild`（6），此前所有构建保持免费；内购商品要先在 App Store Connect 创建（`docs/ios-pro.md`），并随这一版一起提交审核。
- [ ] **Archive 并上传**：Xcode → Product → Archive → Distribute App → App Store Connect。

加密出口合规已在构建设置里声明（`ITSAppUsesNonExemptEncryption = NO`），上传后不会再询问。

## 2. App Store Connect 基本信息

| 字段 | 内容 |
|---|---|
| 名称 | Kanjo（备选：Kanjo – AI Coding Cost） |
| 副标题（≤30 字符） | AI coding cost per repo |
| 主类别 / 次类别 | Developer Tools / Productivity |
| 年龄分级 | 4+（问卷全部选「无」） |
| 价格 | 免费下载；内购 Kanjo Pro（非消耗型，7.99 美元，`com.lanshuagent.kanjo.ios.pro`），创建步骤见 `docs/ios-pro.md` |
| 隐私政策网址 | https://cv.paytonpei.top/kanjo/privacy |
| 技术支持网址 | https://github.com/mammut001/kanjo/issues |
| 营销网址（可选） | https://github.com/mammut001/kanjo |
| 是否需要登录 | 否 |

### 关键词（≤100 字符，英文逗号分隔，不加空格）

```
AI,Claude,Codex,Gemini,tokens,usage,cost,developer,coding,agent,LLM,API,quota,repo,tracker
```

## 3. App 隐私（营养标签）

- **数据收集**：选「否，我们不从此 App 收集数据」。
  依据：App 只读取用户自己 iCloud 私有数据库里的记录，开发者无法访问；没有分析、广告、崩溃上报 SDK，
  也没有自己的服务器。
- **追踪**：否。`PrivacyInfo.xcprivacy` 中 `NSPrivacyTracking = false`，只声明了 UserDefaults（CA92.1）。

## 4. 审核备注（App Review Information → Notes，英文）

```
Kanjo for iPhone is a read-only companion to Kanjo for Mac, a free, open-source
menu bar app (https://github.com/mammut001/kanjo) that estimates how much AI coding
agents (Claude Code, Codex, Gemini/Antigravity and others) cost per git repository,
from local log files on the Mac.

The Mac app writes a usage snapshot to the user's own iCloud private database
(CloudKit). The iPhone app reads that snapshot and displays it. There is no account,
no server of ours, and no data collection.

How to review without a Mac running Kanjo:
1. Launch the app. With no snapshot in iCloud it shows "No snapshot yet".
2. Tap "Preview Sample Data". The app loads a bundled sample snapshot and shows the
   full interface: overview, subscription value, quota, projects, project details
   and the per-model breakdown.
3. Home and Lock Screen widgets also show the sample data (marked "Sample")
   while the app is in sample mode: long-press the Home Screen, tap Edit >
   Add Widget, and choose Kanjo.
4. Tap "Exit" in the sample banner to return. The widgets then go back to
   "Open Kanjo to set up sync".

All amounts are API-equivalent estimates (tokens x public API price), not money the
user has paid; the app states this next to every total.

In-app purchase (Kanjo Pro, one-time, non-consumable):
Kanjo Pro unlocks the Home and Lock Screen widgets, the Widget order screen, the usage
share card and the extra time ranges (7 days, 30 days, last week, since reset, billing
cycle). The overview (all time and today), quotas and drill-downs are free. These
features are locked while the sample data is shown too, so the paywall can be reviewed
without a Mac, and they unlock there as soon as the purchase completes.
How to test the purchase:
1. Tap "Preview Sample Data" (or launch with a Mac snapshot).
2. Tap the gear at the top right, then Kanjo Pro; or open the range menu at the top
   of Overview and choose a locked range (shown with a lock); or tap the share icon on
   Overview. Each opens the Kanjo Pro sheet.
3. Tap the "Unlock for <price>" button and complete the purchase with a sandbox
   Apple Account. The sheet changes to "Kanjo Pro is unlocked".
4. To test Restore: on the same sheet tap "Restore Purchases" (also in Settings, the
   gear at the top right). A fresh install restores the purchase after signing in.
```

## 5. 商店描述

### English

```
How much did your AI coding agents cost, per project?

Kanjo for iPhone shows the numbers Kanjo for Mac works out from your local AI coding
agent logs: total cost, tokens, sessions, and the split by project, agent and model.

• Overview: total cost and tokens for today, 7 days, 30 days or all time
• Projects: what each git repository cost across every agent you used on it
• Models: which models did the work
• Subscriptions: what your plan's usage would have cost on API billing, and your
  5-hour and weekly quota

Supports Claude Code, Codex CLI, Gemini / Antigravity, Grok, Qwen Code, OpenCode,
Copilot CLI and more.

Private by design: Kanjo for Mac does all the work on your Mac and syncs a summary
through your own iCloud. No account, no server, no tracking.

Requires Kanjo for Mac (free, open source): github.com/mammut001/kanjo

Costs are API-equivalent estimates from public prices, not what you actually paid.
```

### 简体中文

```
你的 AI 编程助手，每个项目花了多少钱？

Kanjo iPhone 版展示 Mac 版 Kanjo 根据本机 AI 编程工具日志算出的结果：总花费、token、会话数，
以及按项目、按工具、按模型的拆分。

• 总览：今天、7 天、30 天或全部时间的总花费和 token
• 项目：每个 git 仓库在所有 AI 工具上的累计花费
• 模型：哪些模型干了最多的活
• 订阅：订阅期内的用量换成 API 价格值多少钱，以及 5 小时和每周额度

支持 Claude Code、Codex CLI、Gemini / Antigravity、Grok、Qwen Code、OpenCode、Copilot CLI 等。

隐私优先：所有统计都在你的 Mac 上完成，只通过你自己的 iCloud 同步汇总结果。
无需账号，没有服务器，不做追踪。

需要配合 Mac 版 Kanjo 使用（免费开源）：github.com/mammut001/kanjo

金额为按公开 API 价格折算的等价成本，不是实际支出。
```

### Français

```
Combien vos agents de code IA ont-ils coûté, projet par projet ?

Kanjo pour iPhone affiche les chiffres que Kanjo pour Mac calcule à partir des
journaux locaux de vos agents de code IA : coût total, tokens, sessions, et la
répartition par projet, par agent et par modèle.

• Vue d'ensemble : coût et tokens sur aujourd'hui, 7 jours, 30 jours ou depuis le début
• Projets : le coût de chaque dépôt git, tous agents confondus
• Modèles : quels modèles ont fait le travail
• Abonnements : ce que votre usage aurait coûté au tarif de l'API, et vos quotas
  sur 5 heures et à la semaine

Prend en charge Claude Code, Codex CLI, Gemini / Antigravity, Grok, Qwen Code,
OpenCode, Copilot CLI et d'autres.

Confidentiel par conception : Kanjo pour Mac fait tout le travail sur votre Mac et
synchronise un résumé via votre propre iCloud. Pas de compte, pas de serveur,
pas de pistage.

Nécessite Kanjo pour Mac (gratuit, open source) : github.com/mammut001/kanjo

Les coûts sont des équivalents estimés à partir des prix publics des API, et non
des montants réellement payés.
```

## 6. 可能被拒的情况与回复要点

| 审核指南 | 可能的理由 | 回复要点 |
|---|---|---|
| 4.2 最低功能 | 「必须先装另一个 App 才能用」 | 这是 Mac App 的配套查看器；审核员可用示例数据完整体验；Mac App 免费开源、可公开下载 |
| 2.1 完整性 | 审核员看到空状态 | 指向审核备注里的「Preview Sample Data」步骤 |
| 5.2 知识产权 | 出现 Claude、OpenAI 等名称 | 只用名称说明兼容的工具，没有使用任何第三方 logo；App 名称和图标不含第三方品牌 |
| 2.3 准确元数据 | 金额被认为误导 | 每个总额旁都标注「API 等价估算，非实际支出」；描述里也写明 |

## 7. 各语言商店文案（名称 / 副标题 / 推广文本 / 关键词 / 更新说明）

iPhone App 现在支持 7 种语言：en、zh-Hans、fr、ja、de、es、hi（App 内语言菜单、小组件、系统语言跟随都一样）。
在 App Store Connect 里为每种语言添加一个本地化版本，按下面的表格填写。长描述在 en / zh-Hans / fr 沿用第 5 节，
ja / de / es / hi 的描述写在各自的小节里。字符数已按 Apple 的上限核对：副标题 ≤30、推广文本 ≤170、关键词 ≤100、描述 ≤4000。

- 名称统一用 `Kanjo`，各语言一样。
- 截图需要每种语言各一套（用「Preview Sample Data」，在 App 内切换语言后截图）。印地语和日语建议先让母语者看一遍再提交。
- 这些译文由 AI 翻译，ja / de / es / hi 还没有母语者校对；上架前请找人过一遍。
- 「已上架的 en / zh-Hans / fr」没有存储过推广文本和更新说明，这里补上了。

## English (en)
| Field | Content |
|---|---|
| Name (≤30 chars) | Kanjo |
| Subtitle (≤30 chars) | AI coding cost per repo |
| Promotional text (≤170 chars) | See what Claude Code, Codex, Gemini and other AI coding agents cost per project, on your iPhone. Tokens, quotas and subscription value at a glance. |
| Keywords (≤100 chars, comma-separated, no spaces) | AI,Claude,Codex,Gemini,tokens,usage,cost,developer,coding,agent,LLM,API,quota,repo,tracker |

**Description**: see section 5, English.

**What's new in this version (≤4000 chars)**
```text
A new look for the whole app and the Home Screen widgets. Each quota is a tank of water: the level is what you have left.

New Subscriptions page: what all your subscriptions cost per month and per year, what is still due this month, and when each one renews. Add video, music, cloud storage and other services by hand, mark a free trial, and get a reminder before it ends.

Amounts, tokens and times are no longer cut short, also with large text. The cache hit rate now matches the chosen time range. Widgets count the same usage as the app, and the time until a quota resets keeps moving.
```

## Français (fr)
| Field | Content |
|---|---|
| Name (≤30 chars) | Kanjo |
| Subtitle (≤30 chars) | Coût du code IA par dépôt |
| Promotional text (≤170 chars) | Découvrez ce que coûtent Claude Code, Codex, Gemini et d'autres agents de code IA, projet par projet, sur votre iPhone. Tokens, quotas et valeur des abonnements. |
| Keywords (≤100 chars, comma-separated, no spaces) | IA,AI,Claude,Codex,Gemini,tokens,usage,coût,développeur,code,agent,LLM,API,quota,dépôt,suivi |

**Description**: voir la section 5, Français.

**What's new in this version (≤4000 chars)**
```text
Une nouvelle apparence pour toute l'app et les widgets de l'écran d'accueil. Chaque quota est un réservoir d'eau : le niveau indique ce qu'il vous reste.

Nouvelle page Abonnements : ce que tous vos abonnements coûtent par mois et par an, ce qu'il reste à payer ce mois-ci et la date de chaque renouvellement. Ajoutez à la main vidéo, musique, stockage cloud et autres services, signalez un essai gratuit et recevez un rappel avant sa fin.

Les montants, les tokens et les heures ne sont plus tronqués, même avec du texte agrandi. Le taux de cache correspond désormais à la période choisie. Les widgets comptent la même utilisation que l'app, et le temps restant avant la réinitialisation d'un quota continue d'avancer.
```

## 简体中文 (zh-Hans)
| Field | Content |
|---|---|
| Name (≤30 chars) | Kanjo |
| Subtitle (≤30 chars) | 按仓库统计 AI 编程花费 |
| Promotional text (≤170 chars) | 在 iPhone 上查看 Claude Code、Codex、Gemini 等 AI 编程工具在每个项目上花了多少钱。token、额度和订阅回本情况，一目了然。 |
| Keywords (≤100 chars, comma-separated, no spaces) | AI,Claude,Codex,Gemini,token,用量,花费,成本,额度,订阅,开发者,编程,助手,LLM,API,仓库 |

**Description**: 见第 5 节「简体中文」。

**What's new in this version (≤4000 chars)**
```text
整个 App 和主屏幕小组件换了新外观。每个额度是一格水，水位就是还剩多少。

新增「订阅」页：所有订阅每月和全年一共要付多少、本月还要扣多少、每个订阅什么时候续费。视频、音乐、云存储等服务可以自己添加，也可以标为免费试用，到期前会提醒你。

金额、token 和时间不再被截断，使用大字体时也一样。缓存命中率按所选的时间范围计算。小组件与应用统计的用量一致，额度重置的剩余时间会持续更新。
```

## Japanese (ja)
| Field | Content |
|---|---|
| Name (≤30 chars) | Kanjo |
| Subtitle (≤30 chars) | AIコーディングの費用をリポジトリ別に |
| Promotional text (≤170 chars) | Claude Code、Codex、GeminiなどのAIコーディングエージェントの費用を、プロジェクト別にiPhoneで確認。トークン、クォータ、サブスクの元が取れているかまでひと目でわかります。 |
| Keywords (≤100 chars, comma-separated, no spaces) | AI,Claude,Codex,Gemini,トークン,コスト,費用,使用量,クォータ,開発者,コーディング,エージェント,LLM,API,リポジトリ,料金,サブスク |

**Description** (≤4000 chars)
```text
AIコーディングエージェントに、プロジェクトごとにいくらかかった？

Kanjo for iPhoneは、Mac版Kanjoがローカルに残るAIコーディングエージェントのログから算出した数字を表示します。合計コスト、トークン、セッション数、そしてプロジェクト別・エージェント別・モデル別の内訳です。

• 概要：今日、7日間、30日間、全期間の合計コストとトークン
• プロジェクト：使ったすべてのエージェントを合算した、gitリポジトリごとのコスト
• モデル：どのモデルが作業を担ったか
• サブスクリプション：プランの使用量をAPI課金にした場合のコストと、5時間・週間のクォータ

Claude Code、Codex CLI、Gemini / Antigravity、Grok、Qwen Code、OpenCode、Copilot CLIなどに対応しています。

プライバシーを最優先：処理はすべてMac版Kanjoがお使いのMac上で行い、集計結果だけをご自身のiCloud経由で同期します。アカウント登録もサーバーも追跡もありません。

Mac版Kanjo(無料・オープンソース)が必要です：github.com/mammut001/kanjo

表示される金額は公開APIの価格から算出したAPI換算の推定値で、実際に支払った金額ではありません。
```

**What's new in this version (≤4000 chars)**
```text
アプリ全体とホーム画面のウィジェットのデザインを一新しました。クォータは水の入ったタンクで表示され、水位が残りの量です。

「サブスクリプション」ページを追加しました。すべてのサブスクの毎月と年間の合計、今月の残りの支払い、それぞれの次の更新日を確認できます。動画、音楽、クラウドストレージなどは手動で追加でき、無料トライアルとして登録すると終了前に通知します。

大きな文字サイズでも、金額、トークン数、時刻が途中で切れなくなりました。キャッシュヒットは選んだ期間の値を表示します。ウィジェットの集計がアプリと一致し、クォータのリセットまでの残り時間も更新され続けます。
```

## German (de)
| Field | Content |
|---|---|
| Name (≤30 chars) | Kanjo |
| Subtitle (≤30 chars) | KI-Coding-Kosten pro Repo |
| Promotional text (≤170 chars) | Was kosten KI-Coding-Agenten pro Projekt? Kanjo zeigt Kosten, Token und Limits je git-Repository – privat, über das eigene iCloud. Ohne Konto, ohne Tracking. |
| Keywords (≤100 chars, comma-separated, no spaces) | KI,AI,Claude,Codex,Gemini,Token,Nutzung,Kosten,Entwickler,Coding,Agent,LLM,API,Limit,Repo,Tracker |

**Description** (≤4000 chars)
```text
Was haben die KI-Coding-Agenten pro Projekt gekostet?

Kanjo für iPhone zeigt die Zahlen, die Kanjo für Mac aus den lokalen Logs der KI-Coding-Agenten berechnet: Gesamtkosten, Token, Sessions und die Aufteilung nach Projekt, Agent und Modell.

• Übersicht: Gesamtkosten und Token für heute, 7 Tage, 30 Tage oder die gesamte Zeit
• Projekte: was jedes git-Repository über alle genutzten Agenten gekostet hat
• Modelle: welche Modelle die Arbeit erledigt haben
• Abonnements: was die Nutzung des Tarifs bei API-Abrechnung gekostet hätte, dazu das 5-Stunden- und das Wochenlimit

Unterstützt werden Claude Code, Codex CLI, Gemini / Antigravity, Grok, Qwen Code, OpenCode, Copilot CLI und mehr.

Privat von Grund auf: Kanjo für Mac erledigt die gesamte Arbeit auf dem Mac und synchronisiert eine Zusammenfassung über das eigene iCloud. Kein Konto, kein Server, kein Tracking.

Erfordert Kanjo für Mac (kostenlos, Open Source): github.com/mammut001/kanjo

Die Kosten sind API-äquivalente Schätzungen auf Basis öffentlicher Preise, nicht der tatsächlich gezahlte Betrag.
```

**What's new in this version (≤4000 chars)**
```text
Neues Aussehen für die ganze App und die Widgets auf dem Home-Bildschirm. Jedes Limit ist ein Wassertank: Der Pegel zeigt, was noch übrig ist.

Neue Seite „Abonnements“: was alle Abos pro Monat und pro Jahr kosten, was diesen Monat noch fällig ist und wann sich jedes Abo verlängert. Video, Musik, Cloud-Speicher und andere Dienste lassen sich von Hand hinzufügen und als Probeabo markieren, mit einer Erinnerung vor dem Ende.

Beträge, Token und Uhrzeiten werden nicht mehr abgeschnitten, auch bei großer Schrift. Die Cache-Trefferquote gilt jetzt für den gewählten Zeitraum. Widgets zählen dieselbe Nutzung wie die App, und die Zeit bis zum Zurücksetzen eines Limits läuft weiter.
```

## Spanish (es)
| Field | Content |
|---|---|
| Name (≤30 chars) | Kanjo |
| Subtitle (≤30 chars) | Costo de IA por repositorio |
| Promotional text (≤170 chars) | Mira cuánto cuestan tus agentes de código con IA en cada proyecto: costo, tokens, sesiones, cuotas y suscripciones, sincronizados desde tu Mac con iCloud. |
| Keywords (≤100 chars, comma-separated, no spaces) | AI,IA,Claude,Codex,Gemini,tokens,costo,gasto,uso,cuota,desarrollador,programación,agente,LLM,API |

**Description** (≤4000 chars)
```text
¿Cuánto han costado tus agentes de programación con IA, proyecto por proyecto?

Kanjo para iPhone muestra las cifras que Kanjo para Mac calcula a partir de los registros locales de tus agentes de programación con IA: costo total, tokens, sesiones y el desglose por proyecto, agente y modelo.

• Resumen: costo total y tokens de hoy, 7 días, 30 días o todo el tiempo
• Proyectos: cuánto costó cada repositorio git entre todos los agentes que usaste en él
• Modelos: qué modelos hicieron el trabajo
• Suscripciones: cuánto habría costado el uso de tu plan con facturación por API, y tus cuotas de 5 horas y semanal

Compatible con Claude Code, Codex CLI, Gemini / Antigravity, Grok, Qwen Code, OpenCode, Copilot CLI y más.

Privado por diseño: Kanjo para Mac hace todo el trabajo en tu Mac y sincroniza un resumen a través de tu propio iCloud. Sin cuenta, sin servidor, sin rastreo.

Requiere Kanjo para Mac (gratis y de código abierto): github.com/mammut001/kanjo

Los costos son estimaciones equivalentes en API calculadas con precios públicos, no lo que realmente pagaste.
```

**What's new in this version (≤4000 chars)**
```text
Nuevo aspecto para toda la app y los widgets de la pantalla de inicio. Cada cuota es un tanque de agua: el nivel es lo que te queda.

Nueva página Suscripciones: cuánto cuestan todas tus suscripciones al mes y al año, qué queda pendiente este mes y cuándo se renueva cada una. Añade a mano vídeo, música, almacenamiento en la nube y otros servicios, marca una prueba gratuita y recibe un aviso antes de que termine.

Los importes, los tokens y las horas ya no aparecen cortados, tampoco con texto grande. Los aciertos de caché ahora corresponden al periodo elegido. Los widgets cuentan el mismo uso que la app, y el tiempo hasta que se restablece una cuota sigue avanzando.
```

## Hindi (hi)
| Field | Content |
|---|---|
| Name (≤30 chars) | Kanjo |
| Subtitle (≤30 chars) | हर रेपो का AI कोडिंग खर्च |
| Promotional text (≤170 chars) | देखें कि आपके AI कोडिंग एजेंट ने हर प्रोजेक्ट, एजेंट और मॉडल पर कितना खर्च किया। टोकन, कोटा और सब्सक्रिप्शन की वैल्यू — Mac वाले Kanjo से iCloud के ज़रिए, बिना अकाउंट के। |
| Keywords (≤100 chars, comma-separated, no spaces) | AI,Claude,Codex,Gemini,टोकन,खर्च,कोटा,डेवलपर,कोडिंग,एजेंट,LLM,API,usage,cost,tokens,git,रेपो |

**Description** (≤4000 chars)
```text
आपके AI कोडिंग एजेंट का हर प्रोजेक्ट पर कितना खर्च हुआ?

Kanjo iPhone ऐप वे आंकड़े दिखाता है जो Mac वाला Kanjo आपके लोकल AI कोडिंग एजेंट लॉग से निकालता है: कुल खर्च, टोकन, सेशन, और प्रोजेक्ट, एजेंट व मॉडल के अनुसार बंटवारा।

• ओवरव्यू: आज, 7 दिन, 30 दिन या अब तक का कुल खर्च और टोकन
• प्रोजेक्ट: हर git रिपॉज़िटरी पर, आपके इस्तेमाल किए सभी एजेंट मिलाकर, कितना खर्च हुआ
• मॉडल: किन मॉडल ने कितना काम किया
• सब्सक्रिप्शन: आपके प्लान के उपयोग का API बिलिंग पर कितना खर्च बनता, और आपका 5-घंटे व साप्ताहिक कोटा

Claude Code, Codex CLI, Gemini / Antigravity, Grok, Qwen Code, OpenCode, Copilot CLI और अन्य को सपोर्ट करता है।

निजता पहले: सारा काम आपके Mac पर Kanjo करता है और केवल सारांश आपके अपने iCloud के ज़रिए सिंक होता है। कोई अकाउंट नहीं, कोई सर्वर नहीं, कोई ट्रैकिंग नहीं।

इसके लिए Mac वाला Kanjo चाहिए (मुफ़्त, ओपन-सोर्स): github.com/mammut001/kanjo

खर्च सार्वजनिक कीमतों से निकाले गए API-समतुल्य अनुमान हैं, आपके असल भुगतान नहीं (API-equivalent estimates, not what you actually paid).
```

**What's new in this version (≤4000 chars)**
```text
पूरे ऐप और होम स्क्रीन के विजेट का नया रूप। हर कोटा पानी की एक टंकी है: पानी का स्तर बताता है कि कितना बचा है।

नया सब्सक्रिप्शन पेज: आपके सारे सब्सक्रिप्शन हर महीने और साल भर में कितने के पड़ते हैं, इस महीने अभी कितना देना है और हर एक कब रिन्यू होगा। वीडियो, म्यूज़िक, क्लाउड स्टोरेज और दूसरी सेवाएँ खुद जोड़ें, मुफ़्त ट्रायल मार्क करें और ख़त्म होने से पहले रिमाइंडर पाएँ।

रकम, टोकन और समय अब बीच में नहीं कटते, बड़े टेक्स्ट के साथ भी नहीं। कैश हिट अब चुनी गई समय-सीमा के हिसाब से दिखता है। विजेट वही इस्तेमाल गिनते हैं जो ऐप गिनता है, और कोटा रीसेट होने तक का समय लगातार अपडेट होता है।
```
