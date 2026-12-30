import KanjoCore
import SwiftUI

/// 订阅页的外观，和 Lifemint 一套：浅海色画布、无阴影的白卡片、圆体字、带水位的合计卡。
/// 只用在订阅清单和编辑页，其余页面还是小票样式。
enum Tide {
    static let canvas = dynamic((0.914, 0.949, 0.945), (0.027, 0.075, 0.090))
    static let card = dynamic((1, 1, 1), (0.055, 0.129, 0.149))
    static let well = dynamic((0.945, 0.969, 0.965), (0.086, 0.176, 0.200))
    static let primary = dynamic((0.031, 0.129, 0.157), (0.918, 0.961, 0.953))
    static let secondary = dynamic((0.216, 0.329, 0.361), (0.690, 0.784, 0.796))
    static let tertiary = dynamic((0.322, 0.435, 0.463), (0.573, 0.678, 0.694))
    static let accent = dynamic((0.55, 0.36, 0.93), (0.678, 0.545, 1.0))
    static let hero = dynamic((0.902, 0.878, 0.984), (0.145, 0.125, 0.251))
    static let ink = dynamic((0.031, 0.169, 0.204), (0.867, 0.945, 0.933))
    static let onInk = dynamic((1, 1, 1), (0.027, 0.075, 0.090))
    static let warning = dynamic((0.655, 0.337, 0), (1.0, 0.690, 0.314))
    static var divider: Color { primary.opacity(0.09) }

    static let heroRadius: CGFloat = 32
    static let cardRadius: CGFloat = 24
    static let controlRadius: CGFloat = 14

    private typealias RGB = (CGFloat, CGFloat, CGFloat)

    private static func dynamic(_ light: RGB, _ dark: RGB) -> Color {
        Color(uiColor: UIColor { traits in
            let v = traits.userInterfaceStyle == .dark ? dark : light
            return UIColor(red: v.0, green: v.1, blue: v.2, alpha: 1)
        })
    }
}

extension View {
    /// 盖掉外层的小票样式。要盖住外层的 `.fontDesign(.monospaced)`，字体写明圆体和这里的 `.fontDesign` 两样都要有。
    func tideSkin() -> some View {
        environment(\.receiptStyle, false)
            .font(.system(.body, design: .rounded))
            .fontDesign(.rounded)
            .foregroundStyle(Tide.primary)
            .tint(Tide.accent)
    }

    func tideCard(padding: CGFloat = 16) -> some View {
        self.padding(padding)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(Tide.card, in: RoundedRectangle(cornerRadius: Tide.cardRadius, style: .continuous))
    }

    /// 合计卡：`level` 是水位，0…1。
    func tideHero(level: Double) -> some View {
        self.padding(20)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background {
                ZStack {
                    Tide.hero
                    TideWater(level: level, shift: 0).fill(Tide.accent.opacity(0.11))
                    TideWater(level: level, shift: 0.42).fill(Tide.accent.opacity(0.11))
                }
                .accessibilityHidden(true)
            }
            .clipShape(RoundedRectangle(cornerRadius: Tide.heroRadius, style: .continuous))
    }

    func tideNavigationBar() -> some View {
        navigationBarTitleDisplayMode(.inline)
            .toolbarBackground(Tide.canvas, for: .navigationBar)
    }
}

/// 一层水。空的时候也留一点底，满的时候留一点顶，波浪总看得见。
struct TideWater: Shape {
    var level: Double
    var shift: Double

    var animatableData: Double {
        get { level }
        set { level = newValue }
    }

    func path(in rect: CGRect) -> Path {
        let shown = 0.06 + 0.88 * min(1, max(0, level))
        let top = rect.maxY - rect.height * shown
        let amplitude = min(6, rect.height * 0.04)
        var path = Path()
        path.move(to: CGPoint(x: rect.minX, y: rect.maxY))
        for step in 0...48 {
            let x = Double(step) / 48
            path.addLine(to: CGPoint(x: rect.minX + rect.width * x,
                                     y: top + amplitude * sin((x + shift) * 2 * .pi)))
        }
        path.addLine(to: CGPoint(x: rect.maxX, y: rect.maxY))
        path.closeSubpath()
        return path
    }
}

/// 选项胶囊。选中时是墨色。
struct TideChip: View {
    let title: String
    var isSelected = false
    /// 放在卡片里时底色用浅一级的凹槽色。
    var inCard = false

    var body: some View {
        Text(title)
            .font(.system(.subheadline, design: .rounded).weight(.semibold))
            .lineLimit(1)
            .foregroundStyle(isSelected ? Tide.onInk : Tide.primary)
            .padding(.horizontal, 14)
            .frame(minHeight: 44)
            .background(isSelected ? Tide.ink : (inCard ? Tide.well : Tide.card),
                        in: RoundedRectangle(cornerRadius: Tide.controlRadius, style: .continuous))
            .contentShape(Rectangle())
            .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

/// 订阅的图标：有品牌标就用品牌标，否则用分类符号。
struct SubscriptionTile: View {
    let category: SubscriptionCategory
    var agent: String?
    var size: CGFloat = 44

    var body: some View {
        RoundedRectangle(cornerRadius: size * 0.32, style: .continuous)
            .fill(category.tint.opacity(0.15))
            .frame(width: size, height: size)
            .overlay {
                if let agent {
                    BrandMarkView(id: agent, size: size * 0.5)
                } else {
                    Image(systemName: category.symbol)
                        .font(.system(size: size * 0.42, weight: .semibold))
                        .foregroundStyle(category.tint)
                }
            }
            .accessibilityHidden(true)
    }
}

extension SubscriptionCategory {
    var title: String {
        switch self {
        case .ai: return L10n.tr("ios.subs.category.ai")
        case .video: return L10n.tr("ios.subs.category.video")
        case .music: return L10n.tr("ios.subs.category.music")
        case .cloud: return L10n.tr("ios.subs.category.cloud")
        case .software: return L10n.tr("ios.subs.category.software")
        case .games: return L10n.tr("ios.subs.category.games")
        case .reading: return L10n.tr("ios.subs.category.reading")
        case .fitness: return L10n.tr("ios.subs.category.fitness")
        case .other: return L10n.tr("ios.subs.category.other")
        }
    }

    var symbol: String {
        switch self {
        case .ai: return "sparkles"
        case .video: return "play.fill"
        case .music: return "music.note"
        case .cloud: return "cloud.fill"
        case .software: return "square.stack.3d.up.fill"
        case .games: return "gamecontroller.fill"
        case .reading: return "book.fill"
        case .fitness: return "figure.run"
        case .other: return "creditcard.fill"
        }
    }

    var tint: Color {
        switch self {
        case .ai: return .orange
        case .video: return .pink
        case .music: return Tide.accent
        case .cloud: return .blue
        case .software: return .teal
        case .games: return .green
        case .reading: return .brown
        case .fitness: return .red
        case .other: return Tide.tertiary
        }
    }
}

extension BillingPeriod {
    var title: String {
        switch self {
        case .monthly: return L10n.tr("ios.subs.period.monthly")
        case .quarterly: return L10n.tr("ios.subs.period.quarterly")
        case .halfYearly: return L10n.tr("ios.subs.period.half_yearly")
        case .yearly: return L10n.tr("ios.subs.period.yearly")
        }
    }
}

/// 常见服务：点一下填好名称和分类。各地价格不同，所以不带价格。
struct SubscriptionService: Identifiable {
    let name: String
    let category: SubscriptionCategory
    var id: String { name }

    init(_ name: String, _ category: SubscriptionCategory) {
        self.name = name
        self.category = category
    }

    private static let global: [SubscriptionService] = [
        .init("Netflix", .video), .init("YouTube Premium", .video), .init("Spotify", .music),
        .init("iCloud+", .cloud), .init("Apple Music", .music), .init("Disney+", .video),
        .init("Amazon Prime", .video), .init("Apple One", .other), .init("Google One", .cloud),
        .init("Microsoft 365", .software), .init("Adobe Creative Cloud", .software), .init("Notion", .software),
        .init("1Password", .software), .init("GitHub", .software), .init("Dropbox", .cloud),
        .init("PlayStation Plus", .games), .init("Xbox Game Pass", .games), .init("Nintendo Switch Online", .games),
        .init("Kindle Unlimited", .reading), .init("Strava", .fitness),
    ]

    private static let chinese: [SubscriptionService] = [
        .init("哔哩哔哩大会员", .video), .init("腾讯视频", .video), .init("爱奇艺", .video), .init("优酷", .video),
        .init("QQ 音乐", .music), .init("网易云音乐", .music), .init("百度网盘", .cloud),
        .init("微信读书", .reading), .init("Keep", .fitness),
    ]

    /// 中文界面先列中文服务。
    static func common(language: String) -> [SubscriptionService] {
        language.hasPrefix("zh") ? chinese + global : global + chinese
    }
}
