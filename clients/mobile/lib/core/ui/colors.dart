import 'package:flutter/material.dart';

import '../saga/saga.dart';

/// The colours of one kind of money on a tile, a chip or a board: the fill, the text on it, and the icon chip. Tiles
/// are flat: one colour each.
@immutable
class MoneyTile {
  const MoneyTile({required this.fill, required this.ink, required this.chip, required this.onChip});

  final Color fill;

  /// Text and icons straight on [fill].
  final Color ink;

  /// The icon chip, on a tile and in a list row.
  final Color chip;
  final Color onChip;

  static MoneyTile lerp(MoneyTile a, MoneyTile b, double t) => MoneyTile(
    fill: Color.lerp(a.fill, b.fill, t)!,
    ink: Color.lerp(a.ink, b.ink, t)!,
    chip: Color.lerp(a.chip, b.chip, t)!,
    onChip: Color.lerp(a.onChip, b.onChip, t)!,
  );
}

/// Every colour of the app, once per theme: "Pine and mint", [light] and [dark]. Widgets read them with
/// `context.colors`; nothing else picks a hex value. The pairs used for text are checked for WCAG AA in
/// `test/core/theme_test.dart`.
@immutable
class WalletColors extends ThemeExtension<WalletColors> {
  const WalletColors({
    required this.brightness,
    required this.page,
    required this.header,
    required this.headerEnd,
    required this.onHeader,
    required this.onHeaderMuted,
    required this.bar,
    required this.barSelected,
    required this.onBarSelected,
    required this.railSelected,
    required this.onRailSelected,
    required this.card,
    required this.raised,
    required this.field,
    required this.rule,
    required this.control,
    required this.track,
    required this.fg,
    required this.fgSecondary,
    required this.muted,
    required this.action,
    required this.onAction,
    required this.selected,
    required this.onSelected,
    required this.balance,
    required this.onBalance,
    required this.tiles,
    required this.lines,
    required this.onLine,
    required this.moneyText,
    required this.done,
    required this.onDone,
    required this.waiting,
    required this.onWaiting,
    required this.alert,
    required this.alertText,
    required this.alertGround,
    required this.shadow,
  });

  final Brightness brightness;
  final Color page;

  /// The shell: the top bar's gradient, then [headerEnd], the solid band that goes on behind the first card (and the
  /// side rail on a tablet).
  final Gradient header;
  final Color headerEnd;
  final Color onHeader;
  final Color onHeaderMuted;

  /// The bottom bar, and the pill behind its selected item.
  final Color bar;
  final Color barSelected;
  final Color onBarSelected;

  /// The selected item of the side rail (on the shell colour).
  final Color railSelected;
  final Color onRailSelected;

  final Color card;
  final Color raised;
  final Color field;
  final Color rule;

  /// Input and control edges: 3:1 on the card (WCAG 1.4.11).
  final Color control;

  /// The way ahead on a saga line.
  final Color track;

  final Color fg;
  final Color fgSecondary;
  final Color muted;

  /// The primary button.
  final Color action;
  final Color onAction;

  /// A selected segment, switch, checkbox and the focus edge.
  final Color selected;
  final Color onSelected;

  final Gradient balance;
  final Color onBalance;

  /// Per kind of money: tiles, strokes (saga lines, 3:1) and text (4.5:1).
  final Map<TransitLine, MoneyTile> tiles;
  final Map<TransitLine, Color> lines;

  /// The check on a step filled with a line colour.
  final Color onLine;
  final Map<TransitLine, Color> moneyText;

  final Color done;
  final Color onDone;
  final Color waiting;
  final Color onWaiting;

  /// Only for what stopped: rejected, failed, declined, destructive.
  final Color alert;
  final Color alertText;
  final Color alertGround;

  final Color shadow;

  MoneyTile tile(TransitLine line) => tiles[line]!;
  Color line(TransitLine line) => lines[line]!;
  Color text(TransitLine line) => moneyText[line]!;

  /// The balance card's sweep: 118 degrees, three stops.
  static const _balanceBegin = Alignment(-1, -0.53);
  static const _balanceEnd = Alignment(1, 0.53);

  static const light = WalletColors(
    brightness: Brightness.light,
    page: Color(0xFFF1F7F4),
    header: LinearGradient(
      begin: Alignment(-0.35, -1),
      end: Alignment(0.35, 1),
      colors: [Color(0xFF0B4D3C), Color(0xFF0E6B52)],
    ),
    headerEnd: Color(0xFF0E6B52),
    onHeader: Color(0xFFFFFFFF),
    onHeaderMuted: Color(0xFFD3EDE2),
    bar: Color(0xFFFFFFFF),
    barSelected: Color(0xFFD6F1E5),
    onBarSelected: Color(0xFF0B4D3C),
    railSelected: Color(0xFFFFFFFF),
    onRailSelected: Color(0xFF0B4D3C),
    card: Color(0xFFFFFFFF),
    raised: Color(0xFFE3F0EA),
    field: Color(0xFFF7FBF9),
    rule: Color(0xFFD3E5DC),
    control: Color(0xFF6A8C7F),
    track: Color(0xFFB9D3C8),
    fg: Color(0xFF0F2A22),
    fgSecondary: Color(0xFF3A5A4E),
    muted: Color(0xFF4D6B60),
    action: Color(0xFF0B6B50),
    onAction: Color(0xFFFFFFFF),
    selected: Color(0xFF0B6B50),
    onSelected: Color(0xFFFFFFFF),
    balance: LinearGradient(
      begin: _balanceBegin,
      end: _balanceEnd,
      colors: [Color(0xFF0B5E47), Color(0xFF0C7A66), Color(0xFF16708C)],
      stops: [0, 0.6, 1],
    ),
    onBalance: Color(0xFFFFFFFF),
    tiles: {
      TransitLine.moneyIn: MoneyTile(
        fill: Color(0xFFD9F4E6),
        ink: Color(0xFF0B4A33),
        chip: Color(0xFF10966A),
        onChip: Color(0xFFFFFFFF),
      ),
      TransitLine.transfer: MoneyTile(
        fill: Color(0xFFFDEBC8),
        ink: Color(0xFF5A3600),
        chip: Color(0xFFE59A12),
        onChip: Color(0xFF2E1A00),
      ),
      TransitLine.withdrawal: MoneyTile(
        fill: Color(0xFFDCEBFB),
        ink: Color(0xFF123E73),
        chip: Color(0xFF2F7BD8),
        onChip: Color(0xFFFFFFFF),
      ),
      TransitLine.identity: MoneyTile(
        fill: Color(0xFFEEE3FB),
        ink: Color(0xFF43217A),
        chip: Color(0xFF8A55D6),
        onChip: Color(0xFFFFFFFF),
      ),
    },
    lines: {
      TransitLine.moneyIn: Color(0xFF10966A),
      TransitLine.transfer: Color(0xFFC77A00),
      TransitLine.withdrawal: Color(0xFF2F7BD8),
      TransitLine.identity: Color(0xFF8A55D6),
    },
    onLine: Color(0xFFFFFFFF),
    moneyText: {
      TransitLine.moneyIn: Color(0xFF0A7350),
      TransitLine.transfer: Color(0xFF8A5300),
      TransitLine.withdrawal: Color(0xFF1F5FB0),
      TransitLine.identity: Color(0xFF6C3BB8),
    },
    done: Color(0xFFD9F4E6),
    onDone: Color(0xFF0B4A33),
    waiting: Color(0xFFFDEBC8),
    onWaiting: Color(0xFF5A3600),
    alert: Color(0xFFC8283A),
    alertText: Color(0xFFB3202C),
    alertGround: Color(0xFFFDE3E5),
    shadow: Color(0x1A0B4D3C),
  );

  static const dark = WalletColors(
    brightness: Brightness.dark,
    page: Color(0xFF08201A),
    header: LinearGradient(
      begin: Alignment(-0.35, -1),
      end: Alignment(0.35, 1),
      colors: [Color(0xFF051713), Color(0xFF0A2A22)],
    ),
    headerEnd: Color(0xFF0A2A22),
    onHeader: Color(0xFFFFFFFF),
    onHeaderMuted: Color(0xFFB5D8CA),
    bar: Color(0xFF0F2E26),
    barSelected: Color(0xFF5EE6B0),
    onBarSelected: Color(0xFF052219),
    railSelected: Color(0xFF5EE6B0),
    onRailSelected: Color(0xFF052219),
    card: Color(0xFF0F2E26),
    raised: Color(0xFF173B32),
    field: Color(0xFF0A231D),
    rule: Color(0xFF21493E),
    control: Color(0xFF5F9A86),
    track: Color(0xFF2C5A4D),
    fg: Color(0xFFEEFAF5),
    fgSecondary: Color(0xFFC0E0D3),
    muted: Color(0xFF8FB8A8),
    action: Color(0xFF5EE6B0),
    onAction: Color(0xFF052219),
    selected: Color(0xFF5EE6B0),
    onSelected: Color(0xFF052219),
    balance: LinearGradient(
      begin: _balanceBegin,
      end: _balanceEnd,
      colors: [Color(0xFF5EE6B0), Color(0xFF3CCFD1), Color(0xFF5AA9EE)],
      stops: [0, 0.6, 1],
    ),
    onBalance: Color(0xFF04201A),
    tiles: {
      TransitLine.moneyIn: MoneyTile(
        fill: Color(0xFF123A2E),
        ink: Color(0xFF9DF0C9),
        chip: Color(0xFF34D39A),
        onChip: Color(0xFF062218),
      ),
      TransitLine.transfer: MoneyTile(
        fill: Color(0xFF3D2C10),
        ink: Color(0xFFFFD991),
        chip: Color(0xFFF5B03A),
        onChip: Color(0xFF2A1800),
      ),
      TransitLine.withdrawal: MoneyTile(
        fill: Color(0xFF142E4F),
        ink: Color(0xFFA9D2FF),
        chip: Color(0xFF5AA6FF),
        onChip: Color(0xFF04182F),
      ),
      TransitLine.identity: MoneyTile(
        fill: Color(0xFF2E1F4D),
        ink: Color(0xFFD9C6FF),
        chip: Color(0xFFB08CFF),
        onChip: Color(0xFF1A0B38),
      ),
    },
    lines: {
      TransitLine.moneyIn: Color(0xFF34D39A),
      TransitLine.transfer: Color(0xFFF5B03A),
      TransitLine.withdrawal: Color(0xFF5AA6FF),
      TransitLine.identity: Color(0xFFB08CFF),
    },
    onLine: Color(0xFF052219),
    moneyText: {
      TransitLine.moneyIn: Color(0xFF5FE3B0),
      TransitLine.transfer: Color(0xFFFFC864),
      TransitLine.withdrawal: Color(0xFF8EC2FF),
      TransitLine.identity: Color(0xFFC9AEFF),
    },
    done: Color(0xFF123A2E),
    onDone: Color(0xFF9DF0C9),
    waiting: Color(0xFF3D2C10),
    onWaiting: Color(0xFFFFD991),
    alert: Color(0xFFFF6B7A),
    alertText: Color(0xFFFFA3AB),
    alertGround: Color(0xFF4A1A26),
    shadow: Color(0x59000000),
  );

  @override
  WalletColors copyWith() => this;

  @override
  WalletColors lerp(WalletColors? other, double t) {
    if (other == null || identical(this, other)) return this;
    Color c(Color Function(WalletColors) of) => Color.lerp(of(this), of(other), t)!;
    Gradient g(Gradient Function(WalletColors) of) => Gradient.lerp(of(this), of(other), t)!;
    Map<TransitLine, Color> m(Map<TransitLine, Color> Function(WalletColors) of) => {
      for (final line in TransitLine.values) line: Color.lerp(of(this)[line], of(other)[line], t)!,
    };
    return WalletColors(
      brightness: t < 0.5 ? brightness : other.brightness,
      page: c((w) => w.page),
      header: g((w) => w.header),
      headerEnd: c((w) => w.headerEnd),
      onHeader: c((w) => w.onHeader),
      onHeaderMuted: c((w) => w.onHeaderMuted),
      bar: c((w) => w.bar),
      barSelected: c((w) => w.barSelected),
      onBarSelected: c((w) => w.onBarSelected),
      railSelected: c((w) => w.railSelected),
      onRailSelected: c((w) => w.onRailSelected),
      card: c((w) => w.card),
      raised: c((w) => w.raised),
      field: c((w) => w.field),
      rule: c((w) => w.rule),
      control: c((w) => w.control),
      track: c((w) => w.track),
      fg: c((w) => w.fg),
      fgSecondary: c((w) => w.fgSecondary),
      muted: c((w) => w.muted),
      action: c((w) => w.action),
      onAction: c((w) => w.onAction),
      selected: c((w) => w.selected),
      onSelected: c((w) => w.onSelected),
      balance: g((w) => w.balance),
      onBalance: c((w) => w.onBalance),
      tiles: {for (final line in TransitLine.values) line: MoneyTile.lerp(tile(line), other.tile(line), t)},
      lines: m((w) => w.lines),
      onLine: c((w) => w.onLine),
      moneyText: m((w) => w.moneyText),
      done: c((w) => w.done),
      onDone: c((w) => w.onDone),
      waiting: c((w) => w.waiting),
      onWaiting: c((w) => w.onWaiting),
      alert: c((w) => w.alert),
      alertText: c((w) => w.alertText),
      alertGround: c((w) => w.alertGround),
      shadow: c((w) => w.shadow),
    );
  }
}

extension WalletColorsOf on BuildContext {
  /// The colours of the theme in force here.
  WalletColors get colors {
    final theme = Theme.of(this);
    return theme.extension<WalletColors>() ??
        (theme.brightness == Brightness.dark ? WalletColors.dark : WalletColors.light);
  }
}
