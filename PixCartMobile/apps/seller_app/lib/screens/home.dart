import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _dashboardProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/seller/dashboard'));
});

class SellerHomeScreen extends ConsumerWidget {
  const SellerHomeScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final session = ref.watch(sessionProvider);
    if (!session.signedIn) return _GuestHome();

    final data = ref.watch(_dashboardProvider);
    return SellerBody(
      onRefresh: () async => ref.invalidate(_dashboardProvider),
      children: [
        data.when(
          data: (d) => _Dashboard(data: d),
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 200)),
            SizedBox(height: 12),
            DelayedFallback(child: SkeletonBlock(height: 160)),
          ]),
          error: (_, _) => Text('Could not load dashboard. Pull down to retry.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _GuestHome extends StatelessWidget {
  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return SellerBody(children: [
      Container(
        padding: const EdgeInsets.all(24),
        decoration: BoxDecoration(
          gradient: LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight, colors: [t.primary, t.primaryDark]),
          borderRadius: BorderRadius.circular(t.radiusXl),
        ),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Container(
            width: 48,
            height: 48,
            decoration: BoxDecoration(color: Colors.white.withValues(alpha: 0.15), borderRadius: BorderRadius.circular(16)),
            alignment: Alignment.center,
            child: const Icon(LucideIcons.store, size: 28, color: Colors.white),
          ),
          const SizedBox(height: 16),
          Text('Seller Hub', style: Tw.x2l(color: Colors.white)),
          const SizedBox(height: 4),
          Text('Manage your products, orders and payouts from your phone.', style: Tw.sm(color: Colors.white.withValues(alpha: 0.8))),
          const SizedBox(height: 20),
          PcButton.text('Sign in', variant: ButtonVariant.outlineLight, size: ButtonSize.lg, onPressed: () => context.go('/login')),
        ]),
      ),
      const SizedBox(height: 8),
      const _FeatureCard(icon: LucideIcons.shoppingBag, title: 'Manage orders', text: 'Accept, process and track your orders.'),
      const _FeatureCard(icon: LucideIcons.package, title: 'Your listings', text: 'Add products, update stock and prices.'),
      const _FeatureCard(icon: LucideIcons.indianRupee, title: 'Track payouts', text: 'See your earnings and payout history.'),
    ]);
  }
}

class _FeatureCard extends StatelessWidget {
  const _FeatureCard({required this.icon, required this.title, required this.text});
  final IconData icon;
  final String title;
  final String text;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return PcCard(
      child: Row(children: [
        Container(
          width: 40,
          height: 40,
          decoration: BoxDecoration(color: t.primaryLight, borderRadius: BorderRadius.circular(12)),
          alignment: Alignment.center,
          child: Icon(icon, size: 20, color: t.primary),
        ),
        const SizedBox(width: 12),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(title, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
          Text(text, style: Tw.sm(color: t.inkSoft)),
        ])),
      ]),
    );
  }
}

class _Dashboard extends StatelessWidget {
  const _Dashboard({required this.data});
  final Json data;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final today = data.obj('today');
    final pending = data.integer('pending_orders');
    final lowStock = data.integer('low_stock');
    final name = data.str('display_name');

    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      Text('Welcome back, ${name.split(' ').first}', style: Tw.x2l(color: t.ink)),
      const SizedBox(height: 12),
      Row(children: [
        Expanded(child: _StatCard(icon: LucideIcons.shoppingBag, label: 'Orders today', value: '${today.integer('orders')}', color: t.primary)),
        const SizedBox(width: 8),
        Expanded(child: _StatCard(icon: LucideIcons.indianRupee, label: 'Revenue today', value: rupees(today.integer('revenue')), color: t.success)),
      ]),
      const SizedBox(height: 8),
      Row(children: [
        Expanded(child: _StatCard(icon: LucideIcons.clock, label: 'Pending', value: '$pending', color: pending > 0 ? t.accent : t.inkSoft, warn: pending > 5)),
        const SizedBox(width: 8),
        Expanded(child: _StatCard(icon: LucideIcons.packageSearch, label: 'Low stock', value: '$lowStock', color: lowStock > 0 ? t.buy : t.inkSoft, warn: lowStock > 0)),
      ]),
      if (pending > 0) ...[
        const SizedBox(height: 12),
        GestureDetector(
          onTap: () => context.go('/orders'),
          child: Container(
            padding: const EdgeInsets.all(16),
            decoration: BoxDecoration(color: t.accentLight, borderRadius: BorderRadius.circular(t.radiusLg)),
            child: Row(children: [
              const Icon(LucideIcons.triangleAlert, size: 18, color: Color(0xFF8A5A00)),
              const SizedBox(width: 10),
              Expanded(child: Text('$pending orders need your attention', style: Tw.sm(weight: Tw.semibold, color: const Color(0xFF8A5A00)))),
              const Icon(LucideIcons.arrowRight, size: 16, color: Color(0xFF8A5A00)),
            ]),
          ),
        ),
      ],
      const SizedBox(height: 16),
      Text('QUICK ACTIONS', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
      const SizedBox(height: 8),
      Row(children: [
        Expanded(child: _QuickAction(icon: LucideIcons.shoppingBag, label: 'Orders', onTap: () => context.go('/orders'))),
        const SizedBox(width: 8),
        Expanded(child: _QuickAction(icon: LucideIcons.package, label: 'Products', onTap: () => context.go('/products'))),
        const SizedBox(width: 8),
        Expanded(child: _QuickAction(icon: LucideIcons.indianRupee, label: 'Payouts', onTap: () => context.go('/payouts'))),
      ]),
      const SizedBox(height: 16),
      _RecentOrders(orders: data.maps('recent_orders')),
    ]);
  }
}

class _StatCard extends StatelessWidget {
  const _StatCard({required this.icon, required this.label, required this.value, required this.color, this.warn = false});
  final IconData icon;
  final String label;
  final String value;
  final Color color;
  final bool warn;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return PcCard(
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Icon(icon, size: 18, color: color),
        const SizedBox(height: 8),
        Text(value, style: Tw.xl(color: warn ? t.buy : t.ink)),
        Text(label, style: Tw.xs(color: t.inkSoft)),
      ]),
    );
  }
}

class _QuickAction extends StatelessWidget {
  const _QuickAction({required this.icon, required this.label, required this.onTap});
  final IconData icon;
  final String label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return GestureDetector(
      onTap: onTap,
      child: PcCard(
        child: Column(children: [
          Icon(icon, size: 24, color: t.primary),
          const SizedBox(height: 4),
          Text(label, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
        ]),
      ),
    );
  }
}

class _RecentOrders extends StatelessWidget {
  const _RecentOrders({required this.orders});
  final List<Json> orders;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    if (orders.isEmpty) return const SizedBox.shrink();
    return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Text('RECENT ORDERS', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
      const SizedBox(height: 8),
      for (final o in orders) ...[
        GestureDetector(
          onTap: () => context.push('/orders/${o.str('id')}'),
          child: PcCard(
            child: Row(children: [
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(o.str('number'), style: Tw.sm(weight: Tw.semibold, color: t.ink)),
                Text('${o.integer('item_count')} items · ${o.str('created_at')}', style: Tw.xs(color: t.inkSoft)),
              ])),
              Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
                Text(rupees(o.integer('total')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
                StatusPill(status: o.str('status')),
              ]),
            ]),
          ),
        ),
        const SizedBox(height: 8),
      ],
    ]);
  }
}
