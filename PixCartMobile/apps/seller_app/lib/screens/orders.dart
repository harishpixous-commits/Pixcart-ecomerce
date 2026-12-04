import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _ordersProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/seller/orders', query: {'page_size': 20}));
});

class SellerOrdersScreen extends ConsumerStatefulWidget {
  const SellerOrdersScreen({super.key});

  @override
  ConsumerState<SellerOrdersScreen> createState() => _SellerOrdersScreenState();
}

class _SellerOrdersScreenState extends ConsumerState<SellerOrdersScreen> {
  String _tab = 'all';

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final data = ref.watch(_ordersProvider);
    return SellerBody(
      onRefresh: () async => ref.invalidate(_ordersProvider),
      children: [
        Text('Orders', style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 8),
        SingleChildScrollView(
          scrollDirection: Axis.horizontal,
          child: Row(children: [
            for (final tab in ['all', 'pending', 'confirmed', 'shipped', 'delivered', 'cancelled'])
              Padding(
                padding: const EdgeInsets.only(right: 6),
                child: GestureDetector(
                  onTap: () => setState(() => _tab = tab),
                  child: Container(
                    padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 6),
                    decoration: BoxDecoration(
                      color: _tab == tab ? t.primary : Colors.white,
                      borderRadius: BorderRadius.circular(999),
                      border: Border.all(color: _tab == tab ? t.primary : t.line),
                    ),
                    child: Text(tab[0].toUpperCase() + tab.substring(1), style: Tw.sm(weight: Tw.semibold, color: _tab == tab ? Colors.white : t.ink)),
                  ),
                ),
              ),
          ]),
        ),
        const SizedBox(height: 4),
        data.when(
          data: (d) {
            var items = d.maps('items');
            if (_tab != 'all') items = items.where((o) => o.str('status') == _tab).toList();
            if (items.isEmpty) {
              return Padding(
                padding: const EdgeInsets.symmetric(vertical: 40),
                child: EmptyState(title: 'No orders', body: _tab == 'all' ? 'Your orders will appear here.' : 'No $_tab orders.'),
              );
            }
            return Column(children: [
              for (final o in items) ...[
                _OrderRow(order: o),
                const SizedBox(height: 8),
              ],
            ]);
          },
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 80)),
            SizedBox(height: 8),
            DelayedFallback(child: SkeletonBlock(height: 80)),
          ]),
          error: (_, _) => Text('Could not load orders.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _OrderRow extends StatelessWidget {
  const _OrderRow({required this.order});
  final Json order;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return GestureDetector(
      onTap: () => context.push('/orders/${order.str('id')}'),
      child: PcCard(
        child: Row(children: [
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Text(order.str('number'), style: Tw.sm(weight: Tw.semibold, color: t.ink)),
              const SizedBox(width: 8),
              StatusPill(status: order.str('status')),
            ]),
            Text('${order.integer('item_count')} items · ${order.str('created_at')}', style: Tw.xs(color: t.inkSoft)),
            if (order.str('customer_name').isNotEmpty)
              Text(order.str('customer_name'), style: Tw.xs(color: t.inkSoft)),
          ])),
          Text(rupees(order.integer('total')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
          const SizedBox(width: 4),
          Icon(LucideIcons.chevronRight, size: 16, color: t.inkFaint),
        ]),
      ),
    );
  }
}
