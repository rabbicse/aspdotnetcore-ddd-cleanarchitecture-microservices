import 'dart:math' as math;

import 'package:flutter/material.dart';

import 'common_widgets.dart';
import 'theme.dart';

/// The page behind every screen: the page colour and, in the dark theme, two soft washes of colour.
class WalletBackground extends StatelessWidget {
  const WalletBackground({super.key, required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    return ColoredBox(
      color: colors.page,
      child: DecoratedBox(
        decoration: BoxDecoration(
          gradient: RadialGradient(
            center: Alignment.topRight,
            radius: 1.3,
            colors: [colors.pageWash, colors.pageWash.withValues(alpha: 0)],
          ),
        ),
        child: DecoratedBox(
          decoration: BoxDecoration(
            gradient: RadialGradient(
              center: Alignment.bottomLeft,
              radius: 1.2,
              colors: [colors.pageWashLow, colors.pageWashLow.withValues(alpha: 0)],
            ),
          ),
          child: child,
        ),
      ),
    );
  }
}

/// A [Scaffold] on the [WalletBackground].
class WalletScaffold extends StatelessWidget {
  const WalletScaffold({super.key, this.appBar, required this.body, this.bottomNavigationBar});

  final PreferredSizeWidget? appBar;
  final Widget body;
  final Widget? bottomNavigationBar;

  @override
  Widget build(BuildContext context) => WalletBackground(
    child: Scaffold(
      backgroundColor: Colors.transparent,
      appBar: appBar,
      body: body,
      bottomNavigationBar: bottomNavigationBar,
    ),
  );
}

/// The top bar on the coloured header; a [BandedScroll] under it carries the same colour on.
class WalletAppBar extends StatelessWidget implements PreferredSizeWidget {
  const WalletAppBar({super.key, this.title, this.actions = const []});

  final Widget? title;
  final List<Widget> actions;

  @override
  Size get preferredSize => const Size.fromHeight(kToolbarHeight);

  @override
  Widget build(BuildContext context) => AppBar(
    title: title,
    flexibleSpace: DecoratedBox(
      decoration: BoxDecoration(gradient: context.colors.header),
      child: const SizedBox.expand(),
    ),
    actions: [...actions, if (actions.isNotEmpty) const SizedBox(width: 4)],
  );
}

/// A screen's scrolling body: the header's colour goes on behind [header] and the top of [lead] (the first card),
/// and [children] follow on the page. On a tablet the content stays a centred column while the colour keeps the full
/// width. [lazy] builds the children as they scroll in (long lists); forms leave it off, so that every field exists
/// when the form is validated.
class BandedScroll extends StatelessWidget {
  const BandedScroll({
    super.key,
    this.header,
    this.lead,
    this.children = const [],
    this.uncovered = 56,
    this.lazy = false,
    this.alwaysScrolls = false,
  });

  /// Text on the band, in the header's colours.
  final Widget? header;

  /// The first card. Its last [uncovered] pixels are already on the page.
  final Widget? lead;
  final List<Widget> children;
  final double uncovered;
  final bool lazy;

  /// For pull-to-refresh: works even when the content is shorter than the screen.
  final bool alwaysScrolls;

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, constraints) {
      final colors = context.colors;
      final side = math.max(16.0, (constraints.maxWidth - maxContentWidth) / 2);
      final padding = EdgeInsets.fromLTRB(side, 0, side, 32 + MediaQuery.paddingOf(context).bottom);
      final top = Stack(
        clipBehavior: Clip.none,
        children: [
          // Far above the top too: a bouncing overscroll shows more header, not a gap.
          Positioned(
            left: -side,
            right: -side,
            top: -800,
            height: 800,
            child: ColoredBox(color: colors.headerEnd),
          ),
          Positioned(
            left: -side,
            right: -side,
            top: -0.5,
            bottom: lead == null ? 0 : uncovered,
            child: DecoratedBox(
              decoration: BoxDecoration(
                gradient: LinearGradient(
                  begin: Alignment.topCenter,
                  end: Alignment.bottomCenter,
                  colors: [colors.headerEnd, colors.headerFade],
                ),
              ),
            ),
          ),
          Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              if (header case final header?)
                Padding(
                  padding: EdgeInsets.fromLTRB(4, 6, 4, lead == null ? 20 : 18),
                  child: DefaultTextStyle.merge(
                    style: TextStyle(color: colors.onHeader),
                    child: header,
                  ),
                )
              else
                const SizedBox(height: 8),
              ?lead,
            ],
          ),
        ],
      );
      final physics = alwaysScrolls ? const AlwaysScrollableScrollPhysics() : null;
      if (lazy) return ListView(physics: physics, padding: padding, children: [top, ...children]);
      return SingleChildScrollView(
        physics: physics,
        padding: padding,
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [top, ...children]),
      );
    },
  );
}

/// A screen's own heading on the band.
class BandHeading extends StatelessWidget {
  const BandHeading(this.title, {super.key, this.subtitle});

  final String title;
  final String? subtitle;

  @override
  Widget build(BuildContext context) {
    final text = Theme.of(context).textTheme;
    final colors = context.colors;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Semantics(
          header: true,
          child: Text(title, style: text.headlineMedium?.copyWith(color: colors.onHeader)),
        ),
        if (subtitle != null) ...[
          const SizedBox(height: 4),
          Text(subtitle!, style: text.bodyMedium?.copyWith(color: colors.onHeaderMuted)),
        ],
      ],
    );
  }
}
