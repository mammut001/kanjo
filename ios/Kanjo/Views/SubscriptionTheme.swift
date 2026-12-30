import KanjoCore
import SwiftUI

extension View {
    /// 圆体字和海水配色，挂在页面最外层；弹出的页面也会继承。
    func tideSkin() -> some View {
        fontDesign(.rounded)
            .foregroundStyle(Tide.primary)
            .tint(Tide.accent)
    }

    func tideCard(padding: CGFloat = 16) -> some View {
        self.padding(padding)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(Tide.card, in: RoundedRectangle(cornerRadius: Tide.cardRadius, style: .continuous))
    }

    /// 页面顶部的大色块：`level` 是水位，0…1。
    func tideHero(_ tone: TideTone = .spend, level: Double) -> some View {
        self.padding(20)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background { TideWash(tone: tone, level: level) }
            .clipShape(RoundedRectangle(cornerRadius: Tide.heroRadius, style: .continuous))
    }

    /// 主按钮：墨色底。
    func tideButton(isPrimary: Bool = true) -> some View {
        frame(maxWidth: .infinity, minHeight: 44)
            .padding(.horizontal, 12)
            .padding(.vertical, 8)
            .foregroundStyle(isPrimary ? Tide.onInk : Tide.primary)
            .background(isPrimary ? Tide.ink : Tide.track,
                        in: RoundedRectangle(cornerRadius: Tide.controlRadius, style: .continuous))
    }

    func tideNavigationBar() -> some View {
        navigationBarTitleDisplayMode(.inline)
            .toolbarBackground(Tide.canvas, for: .navigationBar)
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
        if let agent {
            BrandTile(agent: agent, size: size)
        } else {
            SymbolTile(symbol: category.symbol, tint: category.tint, size: size)
        }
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
