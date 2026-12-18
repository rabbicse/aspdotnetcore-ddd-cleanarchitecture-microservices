import 'package:flutter/material.dart';

import '../saga/saga.dart';

/// Midnight Transit: the one place the app's colours, type and shapes are defined. Every widget reads them through
/// [ThemeData] or these tokens; nothing else picks a hex value.
abstract final class TransitColors {
  /// The page (scaffold, app bar, bottom bar).
  static const page = Color(0xFF070C22);

  /// Panels, sheets, dialogs, inputs.
  static const surface = Color(0xFF0B1230);

  /// A raised panel inside a sheet (one step lighter, still enamel).
  static const surfaceRaised = Color(0xFF101A3E);

  /// Hairline rules and panel outlines.
  static const hairline = Color(0xFF1B2550);

  /// Input and control boundaries: 3:1 against the page (WCAG 1.4.11).
  static const control = Color(0xFF5A6190);

  /// Text, station ticks and the one action colour.
  static const porcelain = Color(0xFFF4F1EA);

  /// Secondary text: porcelain tinted into midnight (8:1 on the surface).
  static const muted = Color(0xFFA9ACB9);

  /// Tertiary text and timestamps (5:1 on the surface).
  static const faint = Color(0xFF7F849C);

  /// Line inks, strictly assigned.
  static const green = Color(0xFF22B14C);
  static const amber = Color(0xFFFFC20E);
  static const cobalt = Color(0xFF2F6BFF);

  /// Alerts only: rejected, failed, declined, destructive. Strokes and fills.
  static const scarlet = Color(0xFFE21D2D);

  /// Scarlet for text on midnight: the same hue lifted to 6:1 (the pure ink is 3.9:1, too low for small text).
  static const scarletText = Color(0xFFFF5A5F);

  static Color ink(TransitLine line) => switch (line) {
    TransitLine.moneyIn => green,
    TransitLine.transfer => amber,
    TransitLine.withdrawal => cobalt,
    TransitLine.identity => porcelain,
  };
}

abstract final class TransitFonts {
  static const sans = 'Overpass';
  static const mono = 'OverpassMono';

  /// The taka sign, which Overpass does not have.
  static const fallback = ['TakaSign'];

  static const tabular = [FontFeature.tabularFigures()];

  /// Mono text is read character by character (ids, keys, paths): no ligatures, so `ff` in `offset` stays two letters.
  static const monoFeatures = [FontFeature.tabularFigures(), FontFeature.disable('liga'), FontFeature.disable('calt')];
}

/// Text styles outside Material's roles: station labels, ids and keys, money.
abstract final class TransitText {
  /// Uppercase tracked station label (pass the text already in capitals).
  static const station = TextStyle(
    fontFamily: TransitFonts.sans,
    fontFamilyFallback: TransitFonts.fallback,
    fontSize: 11,
    height: 1.2,
    fontWeight: FontWeight.w600,
    letterSpacing: 1.4,
    color: TransitColors.muted,
  );

  /// Ids, idempotency keys, recovery codes, the developer panel.
  static const mono = TextStyle(
    fontFamily: TransitFonts.mono,
    fontFamilyFallback: TransitFonts.fallback,
    fontSize: 12,
    height: 1.35,
    color: TransitColors.muted,
    fontFeatures: TransitFonts.monoFeatures,
  );

  /// An amount in a list or a board.
  static const money = TextStyle(
    fontFamily: TransitFonts.sans,
    fontFamilyFallback: TransitFonts.fallback,
    fontSize: 16,
    height: 1.2,
    fontWeight: FontWeight.w600,
    color: TransitColors.porcelain,
    fontFeatures: TransitFonts.tabular,
  );
}

/// The station label style for [text] in capitals; callers keep the readable text for semantics.
String stationCase(String text) => text.toUpperCase();

const _radius = 6.0;
const _shape = RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(_radius)));

TextTheme _textTheme() {
  TextStyle s(double size, FontWeight weight, {double height = 1.3, double spacing = 0, Color? color}) => TextStyle(
    fontFamily: TransitFonts.sans,
    fontFamilyFallback: TransitFonts.fallback,
    fontSize: size,
    fontWeight: weight,
    height: height,
    letterSpacing: spacing,
    color: color ?? TransitColors.porcelain,
    fontFeatures: TransitFonts.tabular,
  );
  return TextTheme(
    displayLarge: s(56, FontWeight.w700, height: 1.05, spacing: -1.2),
    displayMedium: s(44, FontWeight.w700, height: 1.05, spacing: -0.9),
    displaySmall: s(36, FontWeight.w700, height: 1.1, spacing: -0.6),
    headlineLarge: s(30, FontWeight.w700, height: 1.15, spacing: -0.4),
    headlineMedium: s(26, FontWeight.w700, height: 1.15, spacing: -0.3),
    headlineSmall: s(22, FontWeight.w700, height: 1.2, spacing: -0.2),
    titleLarge: s(20, FontWeight.w600, height: 1.25),
    titleMedium: s(16, FontWeight.w600, height: 1.3, spacing: 0.1),
    titleSmall: s(14, FontWeight.w600, height: 1.3, spacing: 0.2),
    bodyLarge: s(16, FontWeight.w400, height: 1.45),
    bodyMedium: s(14, FontWeight.w400, height: 1.45, color: TransitColors.muted),
    bodySmall: s(12, FontWeight.w400, height: 1.4, color: TransitColors.faint),
    labelLarge: s(14, FontWeight.w700, height: 1.2, spacing: 0.6),
    labelMedium: s(12, FontWeight.w600, height: 1.2, spacing: 1.0, color: TransitColors.muted),
    labelSmall: s(11, FontWeight.w600, height: 1.2, spacing: 1.4, color: TransitColors.muted),
  );
}

/// The app's only theme, built once: a fresh [ThemeData] on every rebuild never compares equal (its state
/// properties are closures), so the theme would animate to itself each time.
final ThemeData transitTheme = buildTransitTheme();

/// The app's only theme: dark, flat enamel, porcelain actions.
ThemeData buildTransitTheme() {
  const scheme = ColorScheme(
    brightness: Brightness.dark,
    primary: TransitColors.porcelain,
    onPrimary: TransitColors.page,
    primaryContainer: TransitColors.surfaceRaised,
    onPrimaryContainer: TransitColors.porcelain,
    secondary: TransitColors.porcelain,
    onSecondary: TransitColors.page,
    secondaryContainer: TransitColors.hairline,
    onSecondaryContainer: TransitColors.porcelain,
    tertiary: TransitColors.porcelain,
    onTertiary: TransitColors.page,
    error: TransitColors.scarletText,
    onError: TransitColors.page,
    errorContainer: TransitColors.surface,
    onErrorContainer: TransitColors.scarletText,
    surface: TransitColors.page,
    onSurface: TransitColors.porcelain,
    onSurfaceVariant: TransitColors.muted,
    surfaceContainerLowest: TransitColors.page,
    surfaceContainerLow: TransitColors.surface,
    surfaceContainer: TransitColors.surface,
    surfaceContainerHigh: TransitColors.surface,
    surfaceContainerHighest: TransitColors.surfaceRaised,
    outline: TransitColors.control,
    outlineVariant: TransitColors.hairline,
    shadow: Colors.black,
    scrim: Color(0xCC03061A),
    inverseSurface: TransitColors.porcelain,
    onInverseSurface: TransitColors.page,
    inversePrimary: TransitColors.page,
    surfaceTint: Colors.transparent,
  );
  final text = _textTheme();
  const disabledFill = Color(0x1FF4F1EA);
  const disabledText = Color(0x66F4F1EA);
  const minSize = Size(64, 48);
  final buttonText = text.labelLarge;

  const hairline = BorderSide(color: TransitColors.hairline);
  OutlineInputBorder inputBorder(Color color, [double width = 1]) => OutlineInputBorder(
    borderRadius: const BorderRadius.all(Radius.circular(_radius)),
    borderSide: BorderSide(color: color, width: width),
  );

  return ThemeData(
    useMaterial3: true,
    brightness: Brightness.dark,
    colorScheme: scheme,
    scaffoldBackgroundColor: TransitColors.page,
    canvasColor: TransitColors.page,
    fontFamily: TransitFonts.sans,
    fontFamilyFallback: TransitFonts.fallback,
    textTheme: text,
    primaryTextTheme: text,
    splashFactory: InkRipple.splashFactory,
    materialTapTargetSize: MaterialTapTargetSize.padded,
    visualDensity: VisualDensity.standard,
    dividerTheme: const DividerThemeData(color: TransitColors.hairline, thickness: 1, space: 1),
    iconTheme: const IconThemeData(color: TransitColors.porcelain, size: 22),
    appBarTheme: AppBarTheme(
      backgroundColor: TransitColors.page,
      foregroundColor: TransitColors.porcelain,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      scrolledUnderElevation: 0,
      centerTitle: false,
      titleSpacing: 16,
      titleTextStyle: text.titleLarge,
      shape: const Border(bottom: hairline),
    ),
    cardTheme: CardThemeData(
      color: TransitColors.surface,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      margin: EdgeInsets.zero,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(8)), side: hairline),
    ),
    filledButtonTheme: FilledButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(minSize),
        padding: const WidgetStatePropertyAll(EdgeInsets.symmetric(horizontal: 20, vertical: 12)),
        shape: const WidgetStatePropertyAll(_shape),
        textStyle: WidgetStatePropertyAll(buttonText),
        elevation: const WidgetStatePropertyAll(0),
        backgroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.disabled) ? disabledFill : TransitColors.porcelain,
        ),
        foregroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.disabled) ? disabledText : TransitColors.page,
        ),
        overlayColor: const WidgetStatePropertyAll(Color(0x1F070C22)),
      ),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(minSize),
        padding: const WidgetStatePropertyAll(EdgeInsets.symmetric(horizontal: 18, vertical: 12)),
        shape: const WidgetStatePropertyAll(_shape),
        textStyle: WidgetStatePropertyAll(buttonText),
        foregroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.disabled) ? disabledText : TransitColors.porcelain,
        ),
        side: WidgetStateProperty.resolveWith(
          (states) => BorderSide(
            color: states.contains(WidgetState.disabled) ? const Color(0x40F4F1EA) : TransitColors.porcelain,
            width: 1.5,
          ),
        ),
        overlayColor: const WidgetStatePropertyAll(Color(0x14F4F1EA)),
      ),
    ),
    textButtonTheme: TextButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(minSize),
        shape: const WidgetStatePropertyAll(_shape),
        textStyle: WidgetStatePropertyAll(buttonText),
        foregroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.disabled) ? disabledText : TransitColors.porcelain,
        ),
        overlayColor: const WidgetStatePropertyAll(Color(0x14F4F1EA)),
      ),
    ),
    iconButtonTheme: IconButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(Size(48, 48)),
        foregroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.disabled) ? disabledText : TransitColors.porcelain,
        ),
        overlayColor: const WidgetStatePropertyAll(Color(0x1AF4F1EA)),
      ),
    ),
    segmentedButtonTheme: SegmentedButtonThemeData(
      style: ButtonStyle(
        minimumSize: const WidgetStatePropertyAll(Size(48, 48)),
        textStyle: WidgetStatePropertyAll(text.labelLarge?.copyWith(letterSpacing: 0.3)),
        shape: const WidgetStatePropertyAll(_shape),
        side: const WidgetStatePropertyAll(BorderSide(color: TransitColors.control)),
        backgroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.selected) ? TransitColors.porcelain : Colors.transparent,
        ),
        foregroundColor: WidgetStateProperty.resolveWith(
          (states) => states.contains(WidgetState.selected) ? TransitColors.page : TransitColors.porcelain,
        ),
        overlayColor: const WidgetStatePropertyAll(Color(0x14F4F1EA)),
      ),
    ),
    inputDecorationTheme: InputDecorationTheme(
      filled: true,
      fillColor: TransitColors.surface,
      contentPadding: const EdgeInsets.symmetric(horizontal: 14, vertical: 16),
      labelStyle: text.bodyLarge?.copyWith(color: TransitColors.muted),
      floatingLabelStyle: text.bodyMedium?.copyWith(color: TransitColors.porcelain, fontWeight: FontWeight.w600),
      hintStyle: text.bodyLarge?.copyWith(color: TransitColors.faint),
      helperStyle: text.bodySmall?.copyWith(color: TransitColors.muted),
      helperMaxLines: 3,
      errorMaxLines: 3,
      errorStyle: text.bodySmall?.copyWith(color: TransitColors.scarletText),
      prefixStyle: text.bodyLarge?.copyWith(color: TransitColors.muted),
      border: inputBorder(TransitColors.control),
      enabledBorder: inputBorder(TransitColors.control),
      focusedBorder: inputBorder(TransitColors.porcelain, 2),
      errorBorder: inputBorder(TransitColors.scarlet),
      focusedErrorBorder: inputBorder(TransitColors.scarlet, 2),
      disabledBorder: inputBorder(TransitColors.hairline),
    ),
    textSelectionTheme: const TextSelectionThemeData(
      cursorColor: TransitColors.porcelain,
      selectionColor: Color(0x552F6BFF),
      selectionHandleColor: TransitColors.porcelain,
    ),
    dialogTheme: DialogThemeData(
      backgroundColor: TransitColors.surface,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.all(Radius.circular(10)),
        side: BorderSide(color: TransitColors.control),
      ),
      titleTextStyle: text.titleLarge,
      contentTextStyle: text.bodyLarge,
    ),
    bottomSheetTheme: const BottomSheetThemeData(
      backgroundColor: TransitColors.surface,
      surfaceTintColor: Colors.transparent,
      modalBackgroundColor: TransitColors.surface,
      elevation: 0,
      modalElevation: 0,
      showDragHandle: true,
      dragHandleColor: TransitColors.faint,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.vertical(top: Radius.circular(14)),
        side: BorderSide(color: TransitColors.control),
      ),
    ),
    snackBarTheme: SnackBarThemeData(
      backgroundColor: TransitColors.surfaceRaised,
      contentTextStyle: text.bodyMedium?.copyWith(color: TransitColors.porcelain),
      actionTextColor: TransitColors.porcelain,
      behavior: SnackBarBehavior.floating,
      elevation: 0,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.all(Radius.circular(8)),
        side: BorderSide(color: TransitColors.control),
      ),
    ),
    popupMenuTheme: PopupMenuThemeData(
      color: TransitColors.surface,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      textStyle: text.bodyLarge,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.all(Radius.circular(8)),
        side: BorderSide(color: TransitColors.control),
      ),
    ),
    listTileTheme: ListTileThemeData(
      iconColor: TransitColors.muted,
      textColor: TransitColors.porcelain,
      titleTextStyle: text.titleMedium,
      subtitleTextStyle: text.bodyMedium,
      minVerticalPadding: 12,
      contentPadding: const EdgeInsets.symmetric(horizontal: 16),
    ),
    expansionTileTheme: const ExpansionTileThemeData(
      iconColor: TransitColors.porcelain,
      collapsedIconColor: TransitColors.muted,
      textColor: TransitColors.porcelain,
      collapsedTextColor: TransitColors.porcelain,
      shape: Border(),
      collapsedShape: Border(),
    ),
    switchTheme: SwitchThemeData(
      thumbColor: WidgetStateProperty.resolveWith((states) {
        if (states.contains(WidgetState.disabled)) return TransitColors.faint;
        return states.contains(WidgetState.selected) ? TransitColors.page : TransitColors.muted;
      }),
      trackColor: WidgetStateProperty.resolveWith((states) {
        if (states.contains(WidgetState.disabled)) return TransitColors.surface;
        return states.contains(WidgetState.selected) ? TransitColors.porcelain : TransitColors.surface;
      }),
      trackOutlineColor: WidgetStateProperty.resolveWith(
        (states) => states.contains(WidgetState.selected) ? TransitColors.porcelain : TransitColors.control,
      ),
    ),
    checkboxTheme: CheckboxThemeData(
      fillColor: WidgetStateProperty.resolveWith(
        (states) => states.contains(WidgetState.selected) ? TransitColors.porcelain : Colors.transparent,
      ),
      checkColor: const WidgetStatePropertyAll(TransitColors.page),
      side: const BorderSide(color: TransitColors.control, width: 1.5),
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(3))),
    ),
    progressIndicatorTheme: const ProgressIndicatorThemeData(
      color: TransitColors.porcelain,
      linearTrackColor: TransitColors.hairline,
      circularTrackColor: Colors.transparent,
      linearMinHeight: 2,
    ),
    tooltipTheme: TooltipThemeData(
      decoration: BoxDecoration(color: TransitColors.porcelain, borderRadius: BorderRadius.circular(4)),
      textStyle: text.bodySmall?.copyWith(color: TransitColors.page, fontWeight: FontWeight.w600),
    ),
    datePickerTheme: DatePickerThemeData(
      backgroundColor: TransitColors.surface,
      surfaceTintColor: Colors.transparent,
      headerBackgroundColor: TransitColors.surfaceRaised,
      headerForegroundColor: TransitColors.porcelain,
      dividerColor: TransitColors.hairline,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.all(Radius.circular(10)),
        side: BorderSide(color: TransitColors.control),
      ),
    ),
  );
}
