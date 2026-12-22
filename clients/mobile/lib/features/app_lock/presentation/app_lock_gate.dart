import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/ui/brand.dart';
import '../../../core/ui/theme.dart';
import '../application/app_lock_controller.dart';
import '../data/device_authenticator.dart';

/// Covers the whole app (it sits in `MaterialApp.builder`, above the navigator) with the lock screen while the app
/// lock is engaged, and tells the lock when the app goes to and comes back from the background. The app below keeps
/// its state; it is only hidden.
class AppLockGate extends ConsumerStatefulWidget {
  const AppLockGate({super.key, required this.child});

  final Widget child;

  @override
  ConsumerState<AppLockGate> createState() => _AppLockGateState();
}

class _AppLockGateState extends ConsumerState<AppLockGate> with WidgetsBindingObserver {
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    final lock = ref.read(appLockProvider.notifier);
    switch (state) {
      case AppLifecycleState.hidden || AppLifecycleState.paused:
        lock.onBackground();
      case AppLifecycleState.resumed:
        lock.onForeground();
      case AppLifecycleState.inactive || AppLifecycleState.detached:
        break;
    }
  }

  @override
  Widget build(BuildContext context) {
    final lock = ref.watch(appLockProvider);
    // Until the setting is read, show nothing of the app (it may be locked).
    if (lock.isLoading && !lock.hasValue) return ColoredBox(color: context.colors.page);
    final locked = lock.value?.locked ?? false;
    return Stack(
      fit: StackFit.expand,
      children: [
        ExcludeSemantics(
          excluding: locked,
          child: TickerMode(enabled: !locked, child: widget.child),
        ),
        if (locked) const _LockScreen(),
      ],
    );
  }
}

class _LockScreen extends ConsumerStatefulWidget {
  const _LockScreen();

  @override
  ConsumerState<_LockScreen> createState() => _LockScreenState();
}

class _LockScreenState extends ConsumerState<_LockScreen> {
  bool _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    // Ask straight away; the button is there for a cancelled or failed prompt.
    WidgetsBinding.instance.addPostFrameCallback((_) => _unlock());
  }

  Future<void> _unlock() async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final ok = await ref.read(appLockProvider.notifier).unlock();
      if (!ok && mounted) setState(() => _error = 'Not unlocked. Try again.');
    } on DeviceAuthException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Material(
      key: const Key('appLock'),
      color: context.colors.page,
      child: SafeArea(
        child: Center(
          child: Padding(
            padding: const EdgeInsets.all(24),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                // The mark is drawn for the header's colours: it sits on a disc of them.
                DecoratedBox(
                  decoration: BoxDecoration(gradient: context.colors.header, shape: BoxShape.circle),
                  child: const Padding(padding: EdgeInsets.all(18), child: WalletMark(size: 52)),
                ),
                const SizedBox(height: 20),
                Semantics(header: true, child: Text('$productName is locked', style: theme.textTheme.headlineSmall)),
                const SizedBox(height: 8),
                Text(
                  'Use your fingerprint, face or screen lock to open it.',
                  textAlign: TextAlign.center,
                  style: theme.textTheme.bodyMedium,
                ),
                if (_error != null) ...[
                  const SizedBox(height: 14),
                  Text(
                    _error!,
                    textAlign: TextAlign.center,
                    style: theme.textTheme.bodyMedium?.copyWith(color: context.colors.alertText),
                  ),
                ],
                const SizedBox(height: 28),
                FilledButton.icon(
                  key: const Key('unlock'),
                  onPressed: _busy ? null : _unlock,
                  icon: const Icon(Icons.fingerprint),
                  label: const Text('Unlock'),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
