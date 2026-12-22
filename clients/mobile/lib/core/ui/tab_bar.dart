import 'package:flutter/material.dart';

import 'theme.dart';

class WalletTab {
  const WalletTab({required this.icon, required this.selectedIcon, required this.label});

  final IconData icon;
  final IconData selectedIcon;
  final String label;
}

/// From this width the destinations move from the bottom bar to a side rail.
const railBreakpoint = 840.0;

/// The bottom navigation. Each tab is at least 48 dp tall, a button for screen readers, and reports whether it is
/// selected; the selected one sits on a pill and changes to a filled icon, so colour is never the only sign.
class WalletTabBar extends StatelessWidget {
  const WalletTabBar({super.key, required this.tabs, required this.selectedIndex, required this.onSelected});

  final List<WalletTab> tabs;
  final int selectedIndex;
  final ValueChanged<int> onSelected;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    return Material(
      color: colors.bar,
      shape: Border(top: BorderSide(color: colors.rule)),
      child: SafeArea(
        top: false,
        child: Padding(
          padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 6),
          child: Row(
            children: [
              for (var i = 0; i < tabs.length; i++)
                Expanded(
                  child: _TabButton(
                    tab: tabs[i],
                    selected: i == selectedIndex,
                    onTap: () => onSelected(i),
                    pill: colors.barSelected,
                    onPill: colors.onBarSelected,
                    idle: colors.muted,
                    strong: colors.fg,
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }
}

/// The same destinations as a side rail on the shell colour, for a tablet or a wide window.
class WalletRail extends StatelessWidget {
  const WalletRail({super.key, required this.tabs, required this.selectedIndex, required this.onSelected});

  final List<WalletTab> tabs;
  final int selectedIndex;
  final ValueChanged<int> onSelected;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    return Material(
      color: colors.headerEnd,
      child: SafeArea(
        right: false,
        top: false,
        child: SizedBox(
          width: 104,
          child: SingleChildScrollView(
            padding: const EdgeInsets.fromLTRB(8, 12, 8, 16),
            child: Column(
              children: [
                for (var i = 0; i < tabs.length; i++)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 6),
                    child: _TabButton(
                      tab: tabs[i],
                      selected: i == selectedIndex,
                      onTap: () => onSelected(i),
                      pill: colors.railSelected,
                      onPill: colors.onRailSelected,
                      idle: colors.onHeaderMuted,
                      strong: colors.onHeader,
                    ),
                  ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _TabButton extends StatelessWidget {
  const _TabButton({
    required this.tab,
    required this.selected,
    required this.onTap,
    required this.pill,
    required this.onPill,
    required this.idle,
    required this.strong,
  });

  final WalletTab tab;
  final bool selected;
  final VoidCallback onTap;
  final Color pill;
  final Color onPill;
  final Color idle;

  /// The selected label, beside the pill rather than on it.
  final Color strong;

  @override
  Widget build(BuildContext context) {
    final color = selected ? onPill : idle;
    return Semantics(
      button: true,
      selected: selected,
      label: tab.label,
      onTap: onTap,
      excludeSemantics: true,
      child: InkWell(
        onTap: onTap,
        borderRadius: WalletRadii.controlBorder,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 48),
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 4, horizontal: 2),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                AnimatedContainer(
                  duration: MediaQuery.disableAnimationsOf(context) ? Duration.zero : const Duration(milliseconds: 220),
                  curve: Curves.easeOutExpo,
                  width: 60,
                  height: 32,
                  decoration: BoxDecoration(
                    color: selected ? pill : pill.withValues(alpha: 0),
                    borderRadius: const BorderRadius.all(Radius.circular(99)),
                  ),
                  child: Icon(selected ? tab.selectedIcon : tab.icon, size: 24, color: color),
                ),
                const SizedBox(height: 4),
                Text(
                  tab.label,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  textAlign: TextAlign.center,
                  style: WalletText.label.copyWith(
                    color: selected ? strong : idle,
                    fontWeight: selected ? FontWeight.w700 : null,
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
