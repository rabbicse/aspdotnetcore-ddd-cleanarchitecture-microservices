import 'package:flutter/material.dart';

import '../saga/saga.dart';

/// The colours of one kind of money on a tile, a chip or a board: the fill, the text on it, and the icon chip.
@immutable
class MoneyTile {
  const MoneyTile({required this.fill, required this.ink, required this.chip, required this.onChip});

  final Gradient fill;

  /// Text and icons straight on [fill].
  final Color ink;

  /// The icon chip, on a tile and in a list row.
  final Gradient chip;
  final Color onChip;

  static MoneyTile lerp(MoneyTile a, MoneyTile b, double t) => MoneyTile(
    fill: Gradient.lerp(a.fill, b.fill, t)!,
    ink: Color.lerp(a.ink, b.ink, t)!,
    chip: Gradient.lerp(a.chip, b.chip, t)!,
    onChip: Color.lerp(a.onChip, b.onChip, t)!,
  );
}

/// Every colour of the app, once per theme: [light] (Daylight) and [dark] (Film colours). Widgets read them with
/// `context.colors`; nothing else picks a hex value. The pairs used for text are checked for WCAG AA in
/// `test/core/theme_test.dart`.
@immutable
class WalletColors extends ThemeExtension<WalletColors> {
  const WalletColors({
    required this.brightness,
    required this.page,
    required this.pageWash,
    required this.pageWashLow,
    required this.header,
    required this.headerEnd,
    required this.headerFade,
    required this.onHeader,
    required this.onHeaderMuted,
    required this.bar,
    required this.onBarSelected,
    required this.card,
    required this.raised,
    required this.field,
    required this.rule,
    required this.control,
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

  /// Two soft washes over the page, top right and bottom left (clear in the light theme).
  final Color pageWash;
  final Color pageWashLow;

  /// The top bar, then the band that goes on from [headerEnd] to [headerFade] behind the first card.
  final Gradient header;
  final Color headerEnd;
  final Color headerFade;
  final Color onHeader;
  final Color onHeaderMuted;

  /// The bottom bar.
  final Color bar;
  final Color onBarSelected;

  final Color card;
  final Color raised;
  final Color field;
  final Color rule;

  /// Input and control edges: 3:1 on the card (WCAG 1.4.11).
  final Color control;

  final Color fg;
  final Color fgSecondary;
  final Color muted;

  /// The primary button.
  final Gradient action;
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

  static LinearGradient _g(Color a, Color b, [Alignment begin = const Alignment(-1, -0.7)]) =>
      LinearGradient(begin: begin, end: Alignment(-begin.x, -begin.y), colors: [a, b]);
  static LinearGradient _flat(Color c) => _g(c, c);

  static final light = WalletColors(
    brightness: Brightness.light,
    page: const Color(0xFFEEF5F6),
    pageWash: const Color(0x00EEF5F6),
    pageWashLow: const Color(0x00EEF5F6),
    header: const LinearGradient(
      begin: Alignment(0.3, -1),
      end: Alignment(-0.3, 1),
      colors: [Color(0xFF0B6A6E), Color(0xFF09596A)],
    ),
    headerEnd: const Color(0xFF09596A),
    headerFade: const Color(0xFF084A5C),
    onHeader: const Color(0xFFFFFFFF),
    onHeaderMuted: const Color(0xFFCFEAEA),
    bar: const Color(0xFFFFFFFF),
    onBarSelected: const Color(0xFF084A5C),
    card: const Color(0xFFFFFFFF),
    raised: const Color(0xFFE2EEF0),
    field: const Color(0xFFF5FAFB),
    rule: const Color(0xFFD7E5E8),
    control: const Color(0xFF6C8B94),
    fg: const Color(0xFF0C2B33),
    fgSecondary: const Color(0xFF3B5860),
    muted: const Color(0xFF4F6C75),
    action: _flat(const Color(0xFF084A5C)),
    onAction: const Color(0xFFFFFFFF),
    selected: const Color(0xFF084A5C),
    onSelected: const Color(0xFFFFFFFF),
    balance: const LinearGradient(
      begin: Alignment(-1, -0.7),
      end: Alignment(1, 0.7),
      colors: [Color(0xFF0A7F78), Color(0xFF0B6F9C), Color(0xFF3257CF)],
      stops: [0, 0.6, 1],
    ),
    onBalance: const Color(0xFFFFFFFF),
    tiles: {
      TransitLine.moneyIn: MoneyTile(
        fill: _flat(const Color(0xFFD3F5E5)),
        ink: const Color(0xFF064B34),
        chip: _flat(const Color(0xFF0C9F6E)),
        onChip: const Color(0xFFFFFFFF),
      ),
      TransitLine.transfer: MoneyTile(
        fill: _flat(const Color(0xFFFFE9BD)),
        ink: const Color(0xFF5C3500),
        chip: _flat(const Color(0xFFF5A524)),
        onChip: const Color(0xFF3D2000),
      ),
      TransitLine.withdrawal: MoneyTile(
        fill: _flat(const Color(0xFFDBE5FF)),
        ink: const Color(0xFF17317F),
        chip: _flat(const Color(0xFF3867F0)),
        onChip: const Color(0xFFFFFFFF),
      ),
      TransitLine.identity: MoneyTile(
        fill: _flat(const Color(0xFFF1E0FA)),
        ink: const Color(0xFF4F1C73),
        chip: _flat(const Color(0xFF9A4BCB)),
        onChip: const Color(0xFFFFFFFF),
      ),
    },
    lines: const {
      TransitLine.moneyIn: Color(0xFF0C9F6E),
      TransitLine.transfer: Color(0xFFD97F00),
      TransitLine.withdrawal: Color(0xFF3867F0),
      TransitLine.identity: Color(0xFF9A4BCB),
    },
    onLine: const Color(0xFFFFFFFF),
    moneyText: const {
      TransitLine.moneyIn: Color(0xFF08744C),
      TransitLine.transfer: Color(0xFF8A5200),
      TransitLine.withdrawal: Color(0xFF2B52CC),
      TransitLine.identity: Color(0xFF7A34A8),
    },
    done: const Color(0xFFD3F5E5),
    onDone: const Color(0xFF065F41),
    waiting: const Color(0xFFFFE9BD),
    onWaiting: const Color(0xFF5C3500),
    alert: const Color(0xFFD92D3A),
    alertText: const Color(0xFFB3202C),
    alertGround: const Color(0xFFFDE3E5),
    shadow: const Color(0x1A083C4A),
  );

  static final dark = WalletColors(
    brightness: Brightness.dark,
    page: const Color(0xFF1D1640),
    pageWash: const Color(0xFF5B2A86),
    pageWashLow: const Color(0xFF124A6E),
    // The purple wash runs down from the top right, as in the films.
    header: const LinearGradient(
      begin: Alignment(0.9, -1),
      end: Alignment(-0.6, 1),
      colors: [Color(0xFF5B2A86), Color(0xFF4C2578)],
    ),
    headerEnd: const Color(0xFF4C2578),
    headerFade: const Color(0x004C2578),
    onHeader: const Color(0xFFFBF8FF),
    onHeaderMuted: const Color(0xFFDDD5F5),
    bar: const Color(0xFF170F38),
    onBarSelected: const Color(0xFFFFC24A),
    card: const Color(0xFF2E2558),
    raised: const Color(0xFF3B3070),
    field: const Color(0xFF191233),
    rule: const Color(0xFF463A86),
    control: const Color(0xFF8F82D0),
    fg: const Color(0xFFFBF8FF),
    fgSecondary: const Color(0xFFDDD5F5),
    muted: const Color(0xFFBDB3E0),
    action: _g(const Color(0xFFFFCF3F), const Color(0xFFFF9A3D)),
    onAction: const Color(0xFF2A1400),
    selected: const Color(0xFFA78BFA),
    onSelected: const Color(0xFF1B0F3A),
    balance: const LinearGradient(
      begin: Alignment(-1, -0.7),
      end: Alignment(1, 0.7),
      colors: [Color(0xFFFFD23F), Color(0xFFFF8A3D), Color(0xFFFF6A80)],
      stops: [0, 0.55, 1],
    ),
    onBalance: const Color(0xFF2A0F16),
    tiles: {
      TransitLine.moneyIn: _film(const Color(0xFF3FE08F), const Color(0xFF1FD3DC)),
      TransitLine.transfer: _film(const Color(0xFFFFCF3F), const Color(0xFFFF9A3D)),
      TransitLine.withdrawal: _film(const Color(0xFF5FB4FF), const Color(0xFFA98BFF)),
      TransitLine.identity: _film(const Color(0xFFFF9AD8), const Color(0xFFC49BFF)),
    },
    lines: const {
      TransitLine.moneyIn: Color(0xFF2FE0A0),
      TransitLine.transfer: Color(0xFFFFB52E),
      TransitLine.withdrawal: Color(0xFF6AACFF),
      TransitLine.identity: Color(0xFFF58BD0),
    },
    onLine: const Color(0xFF1B0F3A),
    moneyText: const {
      TransitLine.moneyIn: Color(0xFF4CF0B2),
      TransitLine.transfer: Color(0xFFFFC24A),
      TransitLine.withdrawal: Color(0xFF9CC8FF),
      TransitLine.identity: Color(0xFFFFA6DA),
    },
    done: const Color(0xFF1B5752),
    onDone: const Color(0xFF9AF7D2),
    waiting: const Color(0xFF5B3C2C),
    onWaiting: const Color(0xFFFFD78A),
    alert: const Color(0xFFFF5F6D),
    alertText: const Color(0xFFFFA3AB),
    alertGround: const Color(0xFF54203F),
    shadow: const Color(0x33090420),
  );

  static MoneyTile _film(Color a, Color b) =>
      MoneyTile(fill: _g(a, b), ink: const Color(0xFF0D1030), chip: _g(a, b), onChip: const Color(0xFF0D1030));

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
      pageWash: c((w) => w.pageWash),
      pageWashLow: c((w) => w.pageWashLow),
      header: g((w) => w.header),
      headerEnd: c((w) => w.headerEnd),
      headerFade: c((w) => w.headerFade),
      onHeader: c((w) => w.onHeader),
      onHeaderMuted: c((w) => w.onHeaderMuted),
      bar: c((w) => w.bar),
      onBarSelected: c((w) => w.onBarSelected),
      card: c((w) => w.card),
      raised: c((w) => w.raised),
      field: c((w) => w.field),
      rule: c((w) => w.rule),
      control: c((w) => w.control),
      fg: c((w) => w.fg),
      fgSecondary: c((w) => w.fgSecondary),
      muted: c((w) => w.muted),
      action: g((w) => w.action),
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
