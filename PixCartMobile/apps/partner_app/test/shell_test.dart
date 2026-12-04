import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:partner_app/main.dart';
import 'package:pixcart_core/pixcart_core.dart';

void main() {
  testWidgets('the shell opens with the fallback site', (tester) async {
    await tester.pumpWidget(ProviderScope(
      overrides: [siteProvider.overrideWith(_OfflineSite.new)],
      child: const PartnerApp(),
    ));
    await tester.pumpAndSettle();
    expect(find.text('PixCart Partner'), findsOneWidget);
  });
}

class _OfflineSite extends SiteNotifier {
  @override
  Future<Site> build() async => Site.fallback();
}
