import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/http/api_exception.dart';
import 'package:wallet_mobile/core/idempotency/idempotency_keys.dart';

void main() {
  late int counter;
  late IdempotencyKeys keys;

  setUp(() {
    counter = 0;
    keys = IdempotencyKeys(newKey: () => 'key-${++counter}');
  });

  test('reuses the key while the request is unchanged', () {
    expect(keys.keyFor(('w1', 500)), 'key-1');
    expect(keys.keyFor(('w1', 500)), 'key-1');
  });

  test('a changed request is a new attempt with a new key', () {
    keys.keyFor(('w1', 500));
    expect(keys.keyFor(('w1', 600)), 'key-2');
  });

  test('the key survives a network failure and a 5xx, so a retry is safe', () async {
    final sent = <String>[];
    await expectLater(
      keys.run(('w1', 500), (key) async {
        sent.add(key);
        throw const NetworkException('timeout');
      }),
      throwsA(isA<NetworkException>()),
    );
    await expectLater(
      keys.run(('w1', 500), (key) async {
        sent.add(key);
        throw const ApiException(503);
      }),
      throwsA(isA<ApiException>()),
    );
    await keys.run(('w1', 500), (key) async => sent.add(key));

    expect(sent, ['key-1', 'key-1', 'key-1']);
  });

  test('after a success the same request again is a new attempt', () async {
    final first = await keys.run('top-up', (key) async => key);
    final second = await keys.run('top-up', (key) async => key);
    expect(first, isNot(second));
  });

  test('a 4xx is definitive: the next try gets a new key', () async {
    await expectLater(keys.run('transfer', (key) async => throw const ApiException(409)), throwsA(isA<ApiException>()));
    expect(keys.keyFor('transfer'), 'key-2');
  });
}
