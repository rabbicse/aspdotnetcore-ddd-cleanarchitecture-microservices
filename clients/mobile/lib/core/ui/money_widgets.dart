import 'package:flutter/material.dart';

import '../saga/saga.dart';
import 'common_widgets.dart';
import 'theme.dart';

/// The icon of each kind of money, the same on tiles, rows and boards.
IconData iconOf(TransitLine line) => switch (line) {
  TransitLine.moneyIn => Icons.file_download_outlined,
  TransitLine.transfer => Icons.north_east,
  TransitLine.withdrawal => Icons.account_balance_outlined,
  TransitLine.identity => Icons.badge_outlined,
};

/// An icon on a small square in its money's colour. Decoration: the text beside it says what it is.
class IconChip extends StatelessWidget {
  const IconChip({super.key, required this.line, this.icon, this.size = 42, this.onTile = false});

  /// `null` is a neutral chip.
  final TransitLine? line;

  /// Defaults to the line's icon.
  final IconData? icon;
  final double size;

  /// On a tile of the same colour: a shade of the tile where the chip would disappear into it (dark theme).
  final bool onTile;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    final l = line;
    final tile = l == null ? null : colors.tile(l);
    final shade = onTile && colors.brightness == Brightness.dark;
    return ExcludeSemantics(
      child: Container(
        width: size,
        height: size,
        decoration: BoxDecoration(
          color: tile == null ? colors.raised : (shade ? tile.ink.withValues(alpha: 0.16) : null),
          gradient: tile == null || shade ? null : tile.chip,
          borderRadius: BorderRadius.circular(size * 0.3),
        ),
        child: Icon(
          icon ?? (l == null ? Icons.receipt_long_outlined : iconOf(l)),
          size: size * 0.52,
          color: tile == null ? colors.fg : (shade ? tile.ink : tile.onChip),
        ),
      ),
    );
  }
}

/// A card that belongs to one kind of money: a coloured top with its icon, and [child] under it on the card colour.
class MoneyCard extends StatelessWidget {
  const MoneyCard({super.key, required this.line, required this.top, required this.child, this.icon, this.alert = false});

  final TransitLine line;
  final IconData? icon;

  /// On the coloured top, beside the icon; its text is in the tile's ink.
  final Widget top;
  final Widget child;

  /// The operation stopped: the top is in the alert colours.
  final bool alert;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    final tile = colors.tile(line);
    final ink = alert ? colors.alertText : tile.ink;
    return Panel(
      padding: EdgeInsets.zero,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          DecoratedBox(
            decoration: BoxDecoration(color: alert ? colors.alertGround : null, gradient: alert ? null : tile.fill),
            child: Padding(
              padding: const EdgeInsets.all(18),
              child: Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  IconChip(line: line, icon: icon, onTile: !alert),
                  const SizedBox(width: 14),
                  Expanded(
                    child: DefaultTextStyle.merge(
                      style: Theme.of(context).textTheme.bodyMedium?.copyWith(color: ink),
                      child: top,
                    ),
                  ),
                ],
              ),
            ),
          ),
          Padding(padding: const EdgeInsets.fromLTRB(18, 18, 18, 20), child: child),
        ],
      ),
    );
  }
}
