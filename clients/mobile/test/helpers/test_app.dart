import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/app/app.dart';
import 'package:wallet_mobile/app/providers.dart';
import 'package:wallet_mobile/core/config/app_config.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';
import 'package:wallet_mobile/features/app_lock/data/device_authenticator.dart';

/// Stands in for biometrics / the device credential: answers [result] (or throws [error]) and counts the prompts.
class FakeDeviceAuthenticator implements DeviceAuthenticator {
  FakeDeviceAuthenticator({this.supported = true, this.result = true});

  bool supported;
  bool result;
  DeviceAuthException? error;
  int prompts = 0;

  @override
  Future<bool> isSupported() async => supported;

  @override
  Future<bool> authenticate(String reason) async {
    prompts++;
    if (error != null) throw error!;
    return result;
  }
}

/// A fake backend: every request goes to [handle]; [requests] records them.
class FakeBackend {
  FakeBackend(this.handle);

  final Future<http.Response> Function(http.Request request) handle;
  final requests = <http.Request>[];

  late final client = MockClient((request) {
    requests.add(request);
    return handle(request);
  });

  Iterable<http.Request> where(String method, String path) =>
      requests.where((r) => r.method == method && r.url.path == path);
}

http.Response json(Object body, [int status = 200]) =>
    http.Response(jsonEncode(body), status, headers: {'content-type': 'application/json; charset=utf-8'});

http.Response notFound() => json({'title': 'Not Found', 'status': 404}, 404);

AppConfig testConfig({AuthMode authMode = AuthMode.none}) => AppConfig(
  authMode: authMode,
  kycApiUrl: Uri.parse('http://kyc.test'),
  walletApiUrl: Uri.parse('http://wallet.test'),
  sandboxUrl: Uri.parse('http://sandbox.test'),
  chabiUrl: Uri.parse('http://chabi.test'),
  clientId: 'app_test',
  pollInterval: const Duration(milliseconds: 10),
);

/// Pumps [child] (the whole app by default) against [backend], with an in-memory store.
Future<void> pumpTestApp(
  WidgetTester tester,
  FakeBackend backend, {
  Map<String, String> stored = const {},
  AuthMode authMode = AuthMode.none,
  Widget child = const WalletApp(),
  KeyValueStore? store,
  DeviceAuthenticator? authenticator,
  DateTime Function()? clock,
}) async {
  await tester.pumpWidget(
    ProviderScope(
      // Tests decide when to retry; Riverpod's automatic retry would leave timers running.
      retry: (_, _) => null,
      overrides: [
        appConfigProvider.overrideWithValue(testConfig(authMode: authMode)),
        httpClientProvider.overrideWithValue(backend.client),
        keyValueStoreProvider.overrideWithValue(store ?? InMemoryKeyValueStore(stored)),
        deviceAuthenticatorProvider.overrideWithValue(authenticator ?? FakeDeviceAuthenticator()),
        if (clock != null) clockProvider.overrideWithValue(clock),
      ],
      child: child is WalletApp ? child : MaterialApp(home: child),
    ),
  );
  await tester.pumpAndSettle();
}

/// Walks the app forward until [finder] shows (polling runs on real-looking timers in the test clock).
Future<void> pumpUntilFound(WidgetTester tester, Finder finder, {int maxPumps = 50}) async {
  for (var i = 0; i < maxPumps && finder.evaluate().isEmpty; i++) {
    await tester.pump(const Duration(milliseconds: 20));
  }
  expect(finder, findsWidgets);
}

/// Scrolls [finder] into view, then taps it: the screens put a coloured header and the route above their forms, so
/// in the 800x600 test view the action is often below the fold.
Future<void> tapVisible(WidgetTester tester, Finder finder) async {
  await tester.ensureVisible(finder);
  await tester.pump();
  await tester.tap(finder);
}
