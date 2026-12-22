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
  const IconChip({super.key, required this.line, this.icon, this.size = 42});

  /// `null` is a neutral chip.
  final TransitLine? line;

  /// Defaults to the line's icon.
  final IconData? icon;
  final double size;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    final l = line;
    final tile = l == null ? null : colors.tile(l);
    return ExcludeSemantics(
      child: Container(
        width: size,
        height: size,
        decoration: BoxDecoration(color: tile?.chip ?? colors.raised, borderRadius: BorderRadius.circular(size * 0.3)),
        child: Icon(
          icon ?? (l == null ? Icons.receipt_long_outlined : iconOf(l)),
          size: size * 0.52,
          color: tile?.onChip ?? colors.fg,
        ),
      ),
    );
  }
}

/// A card that belongs to one kind of money: a coloured top with its icon, and [child] under it on the card colour.
class MoneyCard extends StatelessWidget {
  const MoneyCard({
    super.key,
    required this.line,
    required this.top,
    required this.child,
    this.icon,
    this.alert = false,
  });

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
      outline: alert ? colors.alert : null,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          ColoredBox(
            color: alert ? colors.alertGround : tile.fill,
            child: Padding(
              padding: const EdgeInsets.all(18),
              child: Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  if (alert)
                    ExcludeSemantics(
                      child: Container(
                        width: 42,
                        height: 42,
                        decoration: BoxDecoration(color: colors.alert, borderRadius: BorderRadius.circular(12.6)),
                        child: Icon(Icons.error_outline, size: 22, color: colors.alertGround),
                      ),
                    )
                  else
                    IconChip(line: line, icon: icon),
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

/// One way to move money, as a flat tile in its money's colour: the icon chip over (or beside) the name. A
/// [selected] tile carries a ring in its chip colour, so a picked one shows by more than its fill.
class MoneyTileButton extends StatelessWidget {
  const MoneyTileButton({
    super.key,
    required this.line,
    required this.label,
    required this.onPressed,
    this.icon,
    this.horizontal = false,
    this.selected = false,
  });

  final TransitLine line;
  final String label;
  final IconData? icon;
  final VoidCallback onPressed;

  /// The icon beside the name, for a tile that fills a row (narrow screens, large text).
  final bool horizontal;
  final bool selected;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    final tile = colors.tile(line);
    final text = Text(
      label,
      textAlign: horizontal ? TextAlign.start : TextAlign.center,
      maxLines: 2,
      overflow: TextOverflow.ellipsis,
      style: Theme.of(context).textTheme.labelLarge?.copyWith(color: tile.ink),
    );
    final chip = IconChip(line: line, icon: icon, size: 40);
    return Semantics(
      button: true,
      selected: selected,
      label: label,
      excludeSemantics: true,
      onTap: onPressed,
      child: Material(
        color: tile.fill,
        shape: RoundedRectangleBorder(
          borderRadius: WalletRadii.controlBorder,
          side: selected ? BorderSide(color: tile.chip, width: 2) : BorderSide.none,
        ),
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: onPressed,
          overlayColor: WidgetStatePropertyAll(tile.ink.withValues(alpha: 0.08)),
          child: ConstrainedBox(
            constraints: const BoxConstraints(minHeight: 56, minWidth: 48),
            child: Padding(
              padding: horizontal ? const EdgeInsets.fromLTRB(12, 10, 14, 10) : const EdgeInsets.fromLTRB(6, 14, 6, 12),
              child: horizontal
                  ? Row(
                      children: [
                        chip,
                        const SizedBox(width: 12),
                        Expanded(child: text),
                        Icon(Icons.chevron_right, color: tile.ink, size: 22),
                      ],
                    )
                  : Column(mainAxisSize: MainAxisSize.min, children: [chip, const SizedBox(height: 8), text]),
            ),
          ),
        ),
      ),
    );
  }
}

/// The ways money moves, as a row of tiles; on a narrow screen or with large text, one tile per row.
class MoneyTileRow extends StatelessWidget {
  const MoneyTileRow({super.key, required this.tiles});

  final List<MoneyTileButton> tiles;

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, constraints) {
      final perTile = (constraints.maxWidth - 10 * (tiles.length - 1)) / tiles.length;
      // A tile's name must fit beside nothing but its padding: about eight characters of the label style.
      final needed = MediaQuery.textScalerOf(context).scale(15.5) * 5.6 + 12;
      if (perTile >= needed) {
        return IntrinsicHeight(
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              for (var i = 0; i < tiles.length; i++) ...[
                if (i > 0) const SizedBox(width: 10),
                Expanded(child: tiles[i]),
              ],
            ],
          ),
        );
      }
      return Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          for (var i = 0; i < tiles.length; i++) ...[
            if (i > 0) const SizedBox(height: 8),
            MoneyTileButton(
              key: tiles[i].key,
              line: tiles[i].line,
              label: tiles[i].label,
              icon: tiles[i].icon,
              onPressed: tiles[i].onPressed,
              selected: tiles[i].selected,
              horizontal: true,
            ),
          ],
        ],
      );
    },
  );
}
