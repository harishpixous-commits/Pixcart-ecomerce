import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_web_plugins/url_strategy.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import 'router.dart';

void main() {
  usePathUrlStrategy();
  runApp(const ProviderScope(child: PartnerApp()));
}

class PartnerApp extends ConsumerWidget {
  const PartnerApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final siteAsync = ref.watch(siteProvider);
    if (siteAsync.isLoading && !siteAsync.hasValue) return const PcSplash(name: 'PixCart', subtitle: 'Delivery Partner');
    final tokens = ref.watch(tokensProvider);
    final site = ref.watch(siteValueProvider);
    ref.watch(regionalProvider);
    return UpdateChecker(
      child: MaterialApp.router(
        title: site.brandName.isEmpty ? 'PixCart Partner' : '${site.brandName} Partner',
        debugShowCheckedModeBanner: false,
        theme: buildTheme(tokens),
        routerConfig: ref.watch(routerProvider),
      ),
    );
  }
}
