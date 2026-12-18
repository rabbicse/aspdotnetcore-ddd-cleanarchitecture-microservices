import 'package:flutter/material.dart';

import 'theme.dart';

class StationTab {
  const StationTab({required this.icon, required this.label});

  final IconData icon;
  final String label;
}

/// The bottom navigation as a stretch of line: a porcelain track runs across the bar and each destination is a
/// station on it. The selected one is an interchange ring; the others are small stops. Each tab is at least 48 dp
/// tall, a button for screen readers, and reports its selected state.
class StationTabBar extends StatelessWidget {
  const StationTabBar({super.key, required this.tabs, required this.selectedIndex, required this.onSelected});

  final List<StationTab> tabs;
  final int selectedIndex;
  final ValueChanged<int> onSelected;

  static const _trackY = 12.0;

  @override
  Widget build(BuildContext context) {
    return DecoratedBox(
      decoration: const BoxDecoration(
        color: TransitColors.page,
        border: Border(top: BorderSide(color: TransitColors.hairline)),
      ),
      child: SafeArea(
        top: false,
        child: SizedBox(
          height: 74,
          child: Stack(
            children: [
              Positioned(
                left: 0,
                right: 0,
                top: _trackY - 1,
                child: Container(height: 2, color: TransitColors.hairline),
              ),
              Row(
                children: [
                  for (var i = 0; i < tabs.length; i++)
                    Expanded(
                      child: _StationTabButton(tab: tabs[i], selected: i == selectedIndex, onTap: () => onSelected(i)),
                    ),
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _StationTabButton extends StatelessWidget {
  const _StationTabButton({required this.tab, required this.selected, required this.onTap});

  final StationTab tab;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final color = selected ? TransitColors.porcelain : TransitColors.muted;
    return Semantics(
      button: true,
      selected: selected,
      label: tab.label,
      onTap: onTap,
      excludeSemantics: true,
      child: InkWell(
        onTap: onTap,
        child: Column(
          children: [
            SizedBox(
              height: StationTabBar._trackY * 2,
              child: Center(child: _Station(selected: selected)),
            ),
            const SizedBox(height: 4),
            Icon(tab.icon, size: 22, color: color),
            const SizedBox(height: 4),
            Text(
              stationCase(tab.label),
              maxLines: 1,
              style: TransitText.station.copyWith(color: color, fontWeight: selected ? FontWeight.w700 : null),
            ),
          ],
        ),
      ),
    );
  }
}

class _Station extends StatelessWidget {
  const _Station({required this.selected});

  final bool selected;

  @override
  Widget build(BuildContext context) {
    final size = selected ? 16.0 : 9.0;
    return AnimatedContainer(
      duration: MediaQuery.disableAnimationsOf(context) ? Duration.zero : const Duration(milliseconds: 220),
      curve: Curves.easeOutExpo,
      width: size,
      height: size,
      decoration: BoxDecoration(
        shape: BoxShape.circle,
        color: TransitColors.page,
        border: Border.all(color: selected ? TransitColors.porcelain : TransitColors.faint, width: selected ? 3 : 1.5),
      ),
    );
  }
}
