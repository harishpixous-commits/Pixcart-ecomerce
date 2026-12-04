import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

class SellerFrame extends ConsumerWidget {
  const SellerFrame({super.key, required this.child});
  final Widget child;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final site = ref.watch(siteValueProvider);
    return ToastHost(
      child: Scaffold(
        backgroundColor: t.page,
        resizeToAvoidBottomInset: true,
        appBar: AppBar(
          backgroundColor: t.primary,
          foregroundColor: Colors.white,
          title: Text(
            site.brandName.isEmpty ? 'PixCart Seller' : '${site.brandName} Seller Hub',
            style: Tw.xl(color: Colors.white),
          ),
          automaticallyImplyLeading: false,
          elevation: 0,
        ),
        body: SafeArea(bottom: false, child: child),
        bottomNavigationBar: const SellerTabBar(),
      ),
    );
  }
}

class SellerTabBar extends ConsumerWidget {
  const SellerTabBar({super.key});

  static const tabs = [
    ('/', 'Dashboard', LucideIcons.layoutDashboard),
    ('/orders', 'Orders', LucideIcons.shoppingBag),
    ('/products', 'Products', LucideIcons.package),
    ('/payouts', 'Payouts', LucideIcons.indianRupee),
    ('/profile', 'Profile', LucideIcons.user),
  ];

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final path = GoRouterState.of(context).uri.path;
    final session = ref.watch(sessionProvider);
    if (!session.signedIn) return const SizedBox.shrink();
    return Container(
      decoration: BoxDecoration(color: Colors.white, border: Border(top: BorderSide(color: t.line))),
      padding: EdgeInsets.only(bottom: MediaQuery.paddingOf(context).bottom),
      child: Row(children: [
        for (final (href, label, icon) in tabs)
          Expanded(
            child: Semantics(
              button: true,
              selected: href == '/' ? path == '/' : path.startsWith(href),
              label: label,
              excludeSemantics: true,
              child: GestureDetector(
                behavior: HitTestBehavior.opaque,
                onTap: () => context.go(href),
                child: Padding(
                  padding: const EdgeInsets.symmetric(vertical: 8),
                  child: Column(mainAxisSize: MainAxisSize.min, children: [
                    Icon(icon, size: 20, color: (href == '/' ? path == '/' : path.startsWith(href)) ? t.primary : t.inkFaint),
                    const SizedBox(height: 2),
                    Text(label, style: Tw.px(11, line: 11 * 1.625, weight: Tw.medium,
                        color: (href == '/' ? path == '/' : path.startsWith(href)) ? t.primary : t.inkFaint)),
                  ]),
                ),
              ),
            ),
          ),
      ]),
    );
  }
}

class SellerBody extends StatefulWidget {
  const SellerBody({super.key, required this.children, this.onRefresh, this.padding});
  final List<Widget> children;
  final Future<void> Function()? onRefresh;
  final EdgeInsets? padding;

  @override
  State<SellerBody> createState() => _SellerBodyState();
}

class _SellerBodyState extends State<SellerBody> {
  final _scroll = ScrollController();

  @override
  void dispose() {
    _scroll.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    Widget body = SingleChildScrollView(
      controller: _scroll,
      physics: const AlwaysScrollableScrollPhysics(),
      child: Padding(
        padding: widget.padding ?? const EdgeInsets.all(16),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          for (var i = 0; i < widget.children.length; i++) ...[
            if (i > 0) const SizedBox(height: 12),
            widget.children[i],
          ],
        ]),
      ),
    );
    if (widget.onRefresh != null) body = RefreshIndicator(onRefresh: widget.onRefresh!, child: body);
    return body;
  }
}
