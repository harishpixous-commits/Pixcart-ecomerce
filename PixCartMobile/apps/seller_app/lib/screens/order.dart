import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

class SellerOrderScreen extends ConsumerStatefulWidget {
  const SellerOrderScreen({super.key, required this.id});
  final String id;

  @override
  ConsumerState<SellerOrderScreen> createState() => _SellerOrderScreenState();
}

class _SellerOrderScreenState extends ConsumerState<SellerOrderScreen> {
  Json? _order;
  bool _loading = true;
  String? _error;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() { _loading = true; _error = null; });
    try {
      final data = asMap(await ref.read(apiProvider).getMap('/api/seller/orders/${widget.id}'));
      setState(() { _order = data; _loading = false; });
    } catch (e) {
      setState(() { _error = e is ApiError ? e.message : 'Could not load order'; _loading = false; });
    }
  }

  Future<void> _action(String action) async {
    setState(() => _busy = true);
    try {
      final data = asMap(await ref.read(apiProvider).post('/api/seller/orders/${widget.id}/$action'));
      setState(() { _order = data; _busy = false; });
    } catch (e) {
      setState(() => _busy = false);
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(e is ApiError ? e.message : 'Action failed')));
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    if (_loading) return const Center(child: SpinningLoader());
    if (_error != null) {
      return SellerBody(children: [
        EmptyState(title: 'Order not found', body: _error, action: PcButton.text('Go back', onPressed: () => context.pop())),
      ]);
    }
    final order = _order!;
    final status = order.str('status');
    final items = order.maps('items');
    final shipTo = order.obj('ship_to');

    return SellerBody(
      onRefresh: () async => _load(),
      children: [
        Row(children: [
          GestureDetector(onTap: () => context.pop(), child: Icon(LucideIcons.arrowLeft, size: 20, color: t.ink)),
          const SizedBox(width: 12),
          Expanded(child: Text(order.str('number'), style: Tw.xl(color: t.ink))),
          StatusPill(status: status),
        ]),
        Row(children: [
          Expanded(child: _DetailTile(label: 'Payment', value: order.str('payment_method') == 'cod' ? 'COD' : 'Prepaid')),
          Expanded(child: _DetailTile(label: 'Total', value: rupees(order.integer('total')))),
          Expanded(child: _DetailTile(label: 'Items', value: '${items.length}')),
        ]),
        PcCard(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Ship to', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
            const SizedBox(height: 4),
            Text(shipTo.str('full_name'), style: Tw.sm(color: t.ink)),
            Text([shipTo.str('line1'), shipTo.str('line2'), shipTo.str('city'), '${shipTo.str('state')} ${shipTo.str('pincode')}'.trim()].where((s) => s.isNotEmpty).join(', '), style: Tw.sm(color: t.inkSoft)),
          ]),
        ),
        PcCard(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Items', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
            const SizedBox(height: 8),
            for (final item in items) ...[
              Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Container(
                  width: 48,
                  height: 48,
                  decoration: BoxDecoration(color: t.page, borderRadius: BorderRadius.circular(8)),
                  clipBehavior: Clip.antiAlias,
                  child: item.str('image').isNotEmpty
                      ? ProductImage(src: item.str('image'), width: 48, height: 48)
                      : const Icon(LucideIcons.package, size: 20),
                ),
                const SizedBox(width: 10),
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text(item.str('title'), maxLines: 2, overflow: TextOverflow.ellipsis, style: Tw.sm(color: t.ink)),
                  if (item.str('variant_label').isNotEmpty) Text(item.str('variant_label'), style: Tw.xs(color: t.inkSoft)),
                  Text('Qty: ${item.integer('qty')} · ${rupees(item.integer('unit_price'))}', style: Tw.xs(color: t.inkSoft)),
                ])),
                Text(rupees(item.integer('line_total')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
              ]),
              if (item != items.last) const Divider(height: 16),
            ],
          ]),
        ),
        if (_canAct(status))
          PcButton.text(_actionLabel(status), size: ButtonSize.lg, expand: true, loading: _busy, onPressed: _busy ? null : () => _action(_actionPath(status))),
      ],
    );
  }

  bool _canAct(String s) => ['pending', 'confirmed', 'packed'].contains(s);

  String _actionLabel(String s) => switch (s) {
    'pending' => 'Confirm order',
    'confirmed' => 'Mark as packed',
    'packed' => 'Mark as shipped',
    _ => s,
  };

  String _actionPath(String s) => switch (s) {
    'pending' => 'confirm',
    'confirmed' => 'pack',
    'packed' => 'ship',
    _ => s,
  };
}

class _DetailTile extends StatelessWidget {
  const _DetailTile({required this.label, required this.value});
  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Container(
      margin: const EdgeInsets.all(4),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: t.page, borderRadius: BorderRadius.circular(12)),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(label, style: Tw.xs(color: t.inkSoft)),
        Text(value, style: Tw.sm(weight: Tw.bold, color: t.ink)),
      ]),
    );
  }
}
