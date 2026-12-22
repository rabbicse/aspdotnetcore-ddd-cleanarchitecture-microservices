import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../application/theme_mode_controller.dart';

/// The top-bar button that chooses the theme: System, Light or Dark.
class ThemeButton extends ConsumerWidget {
  const ThemeButton({super.key});

  static const _choices = [
    (ThemeMode.system, 'System', Icons.brightness_auto_outlined),
    (ThemeMode.light, 'Light', Icons.light_mode_outlined),
    (ThemeMode.dark, 'Dark', Icons.dark_mode_outlined),
  ];

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final mode = ref.watch(themeModeProvider).value ?? ThemeMode.system;
    final (_, name, icon) = _choices.firstWhere((choice) => choice.$1 == mode);
    return PopupMenuButton<ThemeMode>(
      key: const Key('themeMenu'),
      tooltip: 'Theme: $name',
      icon: Icon(icon),
      position: PopupMenuPosition.under,
      initialValue: mode,
      onSelected: (choice) => ref.read(themeModeProvider.notifier).choose(choice),
      itemBuilder: (context) => [
        for (final (value, label, icon) in _choices)
          CheckedPopupMenuItem(
            key: Key('theme-${value.name}'),
            value: value,
            checked: value == mode,
            child: Row(
              children: [
                Icon(icon, size: 20),
                const SizedBox(width: 12),
                Flexible(child: Text(label)),
              ],
            ),
          ),
      ],
    );
  }
}
