import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../saga/saga.dart';
import 'colors.dart';

export 'colors.dart';

abstract final class WalletFonts {
  static const sans = 'HankenGrotesk';
  static const mono = 'OverpassMono';

  /// The taka sign, which Hanken Grotesk does not have.
  static const fallback = ['TakaSign'];

  /// Money and clocks: every digit one width, so a figure does not jitter as it updates (The Tabular Money Rule).
  static const tabular = [FontFeature.tabularFigures()];

  /// Mono text is read character by character (ids, keys, paths): no ligatures, so `ff` in `offset` stays two letters.
  static const monoFeatures = [FontFeature.tabularFigures(), FontFeature.disable('liga'), FontFeature.disable('calt')];
}

abstract final class WalletRadii {
  static const card = 20.0;
  static const control = 13.0;

  /// The Move money tiles, between a control and a card.
  static const tile = 16.0;
  static const cardBorder = BorderRadius.all(Radius.circular(card));
  static const controlBorder = BorderRadius.all(Radius.circular(control));
  static const tileBorder = BorderRadius.all(Radius.circular(tile));
}

/// Text styles outside Material's roles: small labels, ids and keys, money. They carry no colour of their own: the
/// text around them, or `copyWith`, gives it. Money carries tabular figures, so amounts line up and never jitter.
abstract final class WalletText {
  /// A small label over a value, a step of the saga line, a status.
  static const label = TextStyle(
    fontFamily: WalletFonts.sans,
    fontFamilyFallback: WalletFonts.fallback,
    fontSize: 13,
    height: 1.25,
    fontWeight: FontWeight.w600,
  );

  /// Ids, idempotency keys, recovery codes, the developer panel.
  static const mono = TextStyle(
    fontFamily: WalletFonts.mono,
    fontFamilyFallback: WalletFonts.fallback,
    fontSize: 12.5,
    height: 1.35,
    fontFeatures: WalletFonts.monoFeatures,
  );

  /// An amount in a list or a board.
  static const money = TextStyle(
    fontFamily: WalletFonts.sans,
    fontFamilyFallback: WalletFonts.fallback,
    fontSize: 16,
    height: 1.2,
    fontWeight: FontWeight.w700,
    fontFeatures: WalletFonts.tabular,
  );
}

/// Over the coloured header: light status bar icons in both themes; the system's bottom bar follows the app's.
SystemUiOverlayStyle headerOverlay(WalletColors colors) => SystemUiOverlayStyle(
  statusBarColor: Colors.transparent,
  statusBarIconBrightness: Brightness.light,
  statusBarBrightness: Brightness.dark,
  systemNavigationBarColor: colors.bar,
  systemNavigationBarIconBrightness: colors.brightness == Brightness.dark ? Brightness.light : Brightness.dark,
);

const _shape = RoundedRectangleBorder(borderRadius: WalletRadii.controlBorder);

TextTheme _textTheme(WalletColors colors) {
  TextStyle s(
    double size,
    FontWeight weight, {
    double height = 1.3,
    double spacing = 0,
    Color? color,
    bool tabular = false,
  }) => TextStyle(
    fontFamily: WalletFonts.sans,
    fontFamilyFallback: WalletFonts.fallback,
    fontSize: size,
    fontWeight: weight,
    height: height,
    letterSpacing: spacing,
    color: color ?? colors.fg,
    fontFeatures: tabular ? WalletFonts.tabular : null,
  );
  // Display and headline sizes carry the amounts (the balance, the board), so their digits are tabular.
  return TextTheme(
    displayLarge: s(56, FontWeight.w800, height: 1.05, spacing: -1.6, tabular: true),
    displayMedium: s(48, FontWeight.w800, height: 1.05, spacing: -1.4, tabular: true),
    displaySmall: s(38, FontWeight.w800, height: 1.1, spacing: -1, tabular: true),
    headlineLarge: s(30, FontWeight.w800, height: 1.15, spacing: -0.6, tabular: true),
    headlineMedium: s(26, FontWeight.w700, height: 1.15, spacing: -0.5, tabular: true),
    headlineSmall: s(23, FontWeight.w700, height: 1.2, spacing: -0.4, tabular: true),
    titleLarge: s(19, FontWeight.w700, height: 1.25, spacing: -0.2),
    titleMedium: s(16, FontWeight.w600),
    titleSmall: s(14.5, FontWeight.w700),
    bodyLarge: s(16, FontWeight.w400, height: 1.45),
    bodyMedium: s(14.5, FontWeight.w400, height: 1.45, color: colors.fgSecondary),
    bodySmall: s(13, FontWeight.w400, height: 1.4, color: colors.muted),
    labelLarge: s(15.5, FontWeight.w700, height: 1.2),
    labelMedium: s(13, FontWeight.w600, height: 1.2, color: colors.muted),
    labelSmall: s(12, FontWeight.w600, height: 1.2, color: colors.muted),
  );
}

/// The two themes, built once each: a fresh [ThemeData] on every rebuild never compares equal (its state properties
/// are closures), so the theme would animate to itself each time.
final ThemeData lightTheme = buildWalletTheme(WalletColors.light);
final ThemeData darkTheme = buildWalletTheme(WalletColors.dark);

ThemeData buildWalletTheme(WalletColors c) {
  final scheme = ColorScheme(
    brightness: c.brightness,
    primary: c.selected,
    onPrimary: c.onSelected,
    primaryContainer: c.raised,
    onPrimaryContainer: c.fg,
    secondary: c.selected,
    onSecondary: c.onSelected,
    secondaryContainer: c.raised,
    onSecondaryContainer: c.fg,
    tertiary: c.selected,
    onTertiary: c.onSelected,
    error: c.alertText,
    onError: c.card,
    errorContainer: c.alertGround,
    onErrorContainer: c.alertText,
    surface: c.page,
    onSurface: c.fg,
    onSurfaceVariant: c.muted,
    surfaceContainerLowest: c.page,
    surfaceContainerLow: c.card,
    surfaceContainer: c.card,
    surfaceContainerHigh: c.card,
    surfaceContainerHighest: c.raised,
    outline: c.control,
    outlineVariant: c.rule,
    shadow: c.shadow,
    scrim: const Color(0x99021410),
    inverseSurface: c.fg,
    onInverseSurface: c.page,
    inversePrimary: c.onSelected,
    surfaceTint: Colors.transparent,
  );
  final text = _textTheme(c);
  const minSize = Size(64, 50);
  final press = WidgetStatePropertyAll(c.fg.withValues(alpha: 0.08));
  // No rim: a card is lifted by its shadow alone (`cardShadow`), as on web.
  const cardShape = RoundedRectangleBorder(borderRadius: WalletRadii.cardBorder);

  OutlineInputBorder inputBorder(Color color, [double width = 1.25]) => OutlineInputBorder(
    borderRadius: WalletRadii.controlBorder,
    borderSide: BorderSide(color: color, width: width),
  );
  WidgetStateProperty<Color?> unlessDisabled(Color color) =>
      WidgetStateProperty.resolveWith((states) => states.contains(WidgetState.disabled) ? c.muted : color);
  WidgetStateProperty<Color?> whenSelected(Color color, Color otherwise) =>
      WidgetStateProperty.resolveWith((states) => states.contains(WidgetState.selected) ? color : otherwise);

  return ThemeData(
    useMaterial3: true,
    brightness: c.brightness,
    colorScheme: scheme,
    extensions: [c],
    scaffoldBackgroundColor: c.page,
    canvasColor: c.page,
    fontFamily: WalletFonts.sans,
    fontFamilyFallback: WalletFonts.fallback,
    textTheme: text,
    primaryTextTheme: text,
    splashFactory: InkRipple.splashFactory,
    materialTapTargetSize: MaterialTapTargetSize.padded,
    visualDensity: VisualDensity.standard,
    dividerTheme: DividerThemeData(color: c.rule, thickness: 1, space: 1),
    iconTheme: IconThemeData(color: c.fg, size: 22),
    appBarTheme: AppBarTheme(
      backgroundColor: c.headerEnd,
      foregroundColor: c.onHeader,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      scrolledUnderElevation: 0,
      centerTitle: false,
      titleSpacing: 16,
      titleTextStyle: text.titleLarge?.copyWith(color: c.onHeader),
      iconTheme: IconThemeData(color: c.onHeader, size: 22),
      actionsIconTheme: IconThemeData(color: c.onHeader, size: 22),
      systemOverlayStyle: headerOverlay(c),
    ),
    cardTheme: CardThemeData(
      color: c.card,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      margin: EdgeInsets.zero,
      shape: cardShape,
    ),
    filledButtonTheme: FilledButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(minSize),
        padding: const WidgetStatePropertyAll(EdgeInsets.symmetric(horizontal: 20, vertical: 13)),
        shape: const WidgetStatePropertyAll(_shape),
        textStyle: WidgetStatePropertyAll(text.labelLarge),
        elevation: const WidgetStatePropertyAll(0),
        backgroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.disabled) ? c.raised : c.action,
        ),
        foregroundColor: unlessDisabled(c.onAction),
        iconColor: unlessDisabled(c.onAction),
        overlayColor: WidgetStatePropertyAll(c.onAction.withValues(alpha: 0.14)),
      ),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(minSize),
        padding: const WidgetStatePropertyAll(EdgeInsets.symmetric(horizontal: 18, vertical: 13)),
        shape: const WidgetStatePropertyAll(_shape),
        textStyle: WidgetStatePropertyAll(text.labelLarge),
        backgroundColor: WidgetStatePropertyAll(c.card),
        foregroundColor: unlessDisabled(c.fg),
        iconColor: unlessDisabled(c.fg),
        side: WidgetStateProperty.resolveWith(
          (states) => BorderSide(color: states.contains(WidgetState.disabled) ? c.rule : c.control, width: 1.25),
        ),
        overlayColor: press,
      ),
    ),
    textButtonTheme: TextButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(Size(64, 48)),
        shape: const WidgetStatePropertyAll(_shape),
        textStyle: WidgetStatePropertyAll(text.labelLarge),
        foregroundColor: unlessDisabled(c.fg),
        iconColor: unlessDisabled(c.fg),
        overlayColor: press,
      ),
    ),
    iconButtonTheme: IconButtonThemeData(
      style: ButtonStyle(minimumSize: const WidgetStatePropertyAll(Size(48, 48)), overlayColor: press),
    ),
    segmentedButtonTheme: SegmentedButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(Size(48, 48)),
        // Room above and below for a label that wraps under large text.
        padding: const WidgetStatePropertyAll(EdgeInsets.symmetric(horizontal: 8, vertical: 8)),
        textStyle: WidgetStatePropertyAll(text.labelLarge?.copyWith(fontSize: 14.5)),
        shape: const WidgetStatePropertyAll(_shape),
        side: WidgetStatePropertyAll(BorderSide(color: c.control)),
        backgroundColor: whenSelected(c.selected, c.card),
        foregroundColor: whenSelected(c.onSelected, c.fg),
        iconColor: whenSelected(c.onSelected, c.fg),
        overlayColor: press,
      ),
    ),
    inputDecorationTheme: InputDecorationTheme(
      filled: true,
      fillColor: c.field,
      contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 17),
      labelStyle: text.bodyLarge?.copyWith(color: c.muted),
      floatingLabelStyle: text.bodyMedium?.copyWith(color: c.fg, fontWeight: FontWeight.w600),
      hintStyle: text.bodyLarge?.copyWith(color: c.muted),
      helperStyle: text.bodySmall,
      helperMaxLines: 3,
      errorMaxLines: 3,
      errorStyle: text.bodySmall?.copyWith(color: c.alertText, fontWeight: FontWeight.w600),
      prefixStyle: text.bodyLarge?.copyWith(color: c.muted),
      border: inputBorder(c.control),
      enabledBorder: inputBorder(c.control),
      focusedBorder: inputBorder(c.selected, 2),
      errorBorder: inputBorder(c.alert),
      focusedErrorBorder: inputBorder(c.alert, 2),
      disabledBorder: inputBorder(c.rule),
    ),
    textSelectionTheme: TextSelectionThemeData(
      cursorColor: c.selected,
      selectionColor: c.selected.withValues(alpha: 0.28),
      selectionHandleColor: c.selected,
    ),
    dialogTheme: DialogThemeData(
      backgroundColor: c.card,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      insetPadding: const EdgeInsets.symmetric(horizontal: 24, vertical: 24),
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(24))),
      titleTextStyle: text.headlineSmall,
      contentTextStyle: text.bodyLarge,
    ),
    bottomSheetTheme: BottomSheetThemeData(
      backgroundColor: c.card,
      surfaceTintColor: Colors.transparent,
      modalBackgroundColor: c.card,
      elevation: 0,
      modalElevation: 0,
      showDragHandle: true,
      dragHandleColor: c.control,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(24))),
    ),
    snackBarTheme: SnackBarThemeData(
      backgroundColor: c.fg,
      contentTextStyle: text.bodyMedium?.copyWith(color: c.page, fontWeight: FontWeight.w600),
      actionTextColor: c.page,
      behavior: SnackBarBehavior.floating,
      elevation: 0,
      shape: _shape,
    ),
    popupMenuTheme: PopupMenuThemeData(
      color: c.card,
      surfaceTintColor: Colors.transparent,
      shadowColor: c.shadow,
      elevation: 8,
      textStyle: text.bodyLarge,
      shape: RoundedRectangleBorder(
        borderRadius: const BorderRadius.all(Radius.circular(16)),
        side: BorderSide(color: c.rule),
      ),
    ),
    listTileTheme: ListTileThemeData(
      iconColor: c.muted,
      textColor: c.fg,
      titleTextStyle: text.titleMedium,
      subtitleTextStyle: text.bodyMedium,
      minVerticalPadding: 12,
      contentPadding: const EdgeInsets.symmetric(horizontal: 16),
    ),
    expansionTileTheme: ExpansionTileThemeData(
      iconColor: c.fg,
      collapsedIconColor: c.muted,
      textColor: c.fg,
      collapsedTextColor: c.fg,
      shape: const Border(),
      collapsedShape: const Border(),
    ),
    switchTheme: SwitchThemeData(
      thumbColor: WidgetStateProperty.resolveWith((states) {
        if (states.contains(WidgetState.disabled)) return c.control;
        return states.contains(WidgetState.selected) ? c.onSelected : c.muted;
      }),
      trackColor: WidgetStateProperty.resolveWith((states) {
        if (states.contains(WidgetState.disabled)) return c.card;
        return states.contains(WidgetState.selected) ? c.selected : c.card;
      }),
      trackOutlineColor: whenSelected(c.selected, c.control),
    ),
    checkboxTheme: CheckboxThemeData(
      fillColor: whenSelected(c.selected, Colors.transparent),
      checkColor: WidgetStatePropertyAll(c.onSelected),
      side: BorderSide(color: c.control, width: 1.5),
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(5))),
    ),
    progressIndicatorTheme: ProgressIndicatorThemeData(
      color: c.selected,
      linearTrackColor: c.raised,
      circularTrackColor: Colors.transparent,
      linearMinHeight: 4,
      borderRadius: const BorderRadius.all(Radius.circular(2)),
    ),
    tooltipTheme: TooltipThemeData(
      decoration: BoxDecoration(color: c.fg, borderRadius: BorderRadius.circular(8)),
      textStyle: text.bodySmall?.copyWith(color: c.page, fontWeight: FontWeight.w600),
    ),
    datePickerTheme: DatePickerThemeData(
      backgroundColor: c.card,
      surfaceTintColor: Colors.transparent,
      headerBackgroundColor: c.tile(TransitLine.identity).fill,
      headerForegroundColor: c.tile(TransitLine.identity).ink,
      dividerColor: c.rule,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(24))),
    ),
  );
}
