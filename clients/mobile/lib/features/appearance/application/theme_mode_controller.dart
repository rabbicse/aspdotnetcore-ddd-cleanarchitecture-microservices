import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/storage/key_value_store.dart';

/// Light, dark, or whatever the phone uses (the default). A device setting: it survives sign-out.
final themeModeProvider = AsyncNotifierProvider<ThemeModeController, ThemeMode>(ThemeModeController.new);

class ThemeModeController extends AsyncNotifier<ThemeMode> {
  @override
  Future<ThemeMode> build() async {
    final saved = await ref.watch(keyValueStoreProvider).read(StoreKeys.themeMode);
    return ThemeMode.values.asNameMap()[saved] ?? ThemeMode.system;
  }

  /// Applies [mode] at once, then saves it for the next start.
  Future<void> choose(ThemeMode mode) async {
    state = AsyncData(mode);
    await ref.read(keyValueStoreProvider).write(StoreKeys.themeMode, mode.name);
  }
}
