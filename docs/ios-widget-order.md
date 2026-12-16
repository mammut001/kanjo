# iPhone widget order

Widgets used to fill their slots in a fixed order (Claude, Codex, Antigravity, then alphabetical). The
**Widget order** sheet (top bar, next to the language menu) lets the user decide which subscription goes in
which slot.

- Stored in the App Group defaults: `widgetAgentOrder` (comma-separated agent ids, same format as the
  subscription order) and `widgetAgentHidden`. Main app writes, the widget extension reads
  (`ios/Shared/WidgetAgentLayout.swift`).
- Agents missing from the saved order go after it in the default order; saved agents that no longer exist are
  ignored; at least one subscription must stay on.
- Applies to: Usage (first 3), Quotas Board (first 4, or 3 with balances), Quota (medium, first 2), the
  default agent of the single-agent widgets, and the order of the agent picker. An agent chosen explicitly in a
  widget's own configuration still wins, and the picker still lists hidden agents.
- Every change reloads the widget timelines.
- Covered by `WidgetAgentLayoutTests`.
