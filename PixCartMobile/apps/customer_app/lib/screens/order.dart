import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shop/bill.dart';
import '../shop/frame.dart';

class OrderScreen extends ConsumerStatefulWidget {
  const OrderScreen({super.key, required this.id});
  final String id;

  @override
  ConsumerState<OrderScreen> createState() => _OrderScreenState();
}

class _OrderScreenState extends ConsumerState<OrderScreen> {
  OrderDetail? _order;
  bool _loading = true;
  String? _error;
  bool _cancelling = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() { _loading = true; _error = null; });
    try {
      final data = asMap(await ref.read(apiProvider).getMap('/api/orders/${widget.id}'));
      setState(() { _order = OrderDetail(data); _loading = false; });
    } catch (e) {
      setState(() { _error = ApiError.messageOf(e, 'Could not load order'); _loading = false; });
    }
  }

  Future<void> _cancelSubOrder(SubOrderView sub) async {
    final confirmed = await confirmSheet(
      context,
      title: 'Cancel package?',
      message: 'This will cancel ${sub.items.length} item${sub.items.length == 1 ? '' : 's'} from ${sub.seller?.str('name') ?? 'this seller'}.'
          '${sub.refundIfCancelled > 0 ? ' You will be refunded ${rupees(sub.refundIfCancelled)}.' : ''}',
      confirm: 'Yes, cancel',
      danger: true,
    );
    if (confirmed != true || !mounted) return;
    setState(() => _cancelling = true);
    try {
      await ref.read(apiProvider).post('/api/orders/${widget.id}/sub-orders/${sub.id}/cancel');
      await _load();
    } catch (e) {
      if (mounted) toast(context, ApiError.messageOf(e, 'Could not cancel'), error: true);
    } finally {
      if (mounted) setState(() => _cancelling = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    if (_loading) return const ShopBody(children: [ListSkeleton(title: true)]);
    if (_error != null) {
      return ShopBody(children: [
        EmptyState(title: 'Order not found', body: _error, action: PcButton.text('Your orders', onPressed: () => context.go('/orders'))),
      ]);
    }
    final o = _order!;
    final payLabel = paymentStatusLabel[o.paymentStatus] ?? humanize(o.paymentStatus);
    final methodLabel = o.paymentMethod == 'cod' ? 'Cash on delivery' : 'Paid online';

    return ShopBody(
      gap: 12,
      onRefresh: () async => _load(),
      children: [
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 4),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Order ${o.number}', style: Tw.heading(24, color: t.ink)),
            Text('Placed ${dateTime(o.createdAt)}', style: Tw.sm(color: t.inkSoft)),
          ]),
        ),

        Container(
          padding: const EdgeInsets.all(16),
          decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusXl)),
          child: Row(children: [
            Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('Status', style: Tw.xs(color: t.inkFaint)),
              const SizedBox(height: 2),
              StatusPill(status: o.status, label: subStatusLabel[o.status] ?? humanize(o.status)),
            ])),
            Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
              Text('Payment', style: Tw.xs(color: t.inkFaint)),
              const SizedBox(height: 2),
              Text('$methodLabel · $payLabel', style: Tw.sm(weight: Tw.medium, color: t.ink)),
            ]),
          ]),
        ),

        if (o.shipTo.isNotEmpty) _AddressCard(shipTo: o.shipTo),

        for (final sub in o.subOrders)
          _SubOrderCard(
            sub: sub,
            canCancel: sub.canCancel && !_cancelling,
            onCancel: () => _cancelSubOrder(sub),
          ),

        Container(
          padding: const EdgeInsets.all(16),
          decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusXl)),
          child: BillDetails(
            bill: BillData(
              itemsTotal: o.itemsTotal,
              shippingTotal: o.shippingTotal,
              codFee: o.codFee,
              fees: o.fees,
              tip: o.tip,
              grandTotal: o.grandTotal,
              couponCode: o.couponCode.isNotEmpty ? o.couponCode : null,
              couponDiscount: o.discountTotal,
            ),
            totalLabel: 'Order total',
          ),
        ),

        if (o.refunds.isNotEmpty)
          Container(
            padding: const EdgeInsets.all(16),
            decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusXl)),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('REFUNDS', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
              const SizedBox(height: 8),
              for (final r in o.refunds) ...[
                Row(children: [
                  Icon(LucideIcons.rotateCcw, size: 14, color: t.success),
                  const SizedBox(width: 6),
                  Expanded(child: Text(r.str('reason', 'Refund'), style: Tw.sm(color: t.ink))),
                  Text(rupees(r.integer('amount')), style: Tw.sm(weight: Tw.bold, color: t.success)),
                ]),
                if (r.str('status').isNotEmpty) ...[
                  const SizedBox(height: 2),
                  Text('${humanize(r.str('status'))} · ${date(r.str('created_at'))}', style: Tw.xs(color: t.inkSoft)),
                ],
                const SizedBox(height: 8),
              ],
            ]),
          ),

        if (o.timeline.isNotEmpty) _TimelineCard(timeline: o.timeline),

        Padding(
          padding: const EdgeInsets.symmetric(vertical: 8),
          child: PcButton.text('Need help with this order?', variant: ButtonVariant.ghost, expand: true, onPressed: () {}),
        ),
      ],
    );
  }
}

class _AddressCard extends StatelessWidget {
  const _AddressCard({required this.shipTo});
  final Map<String, String> shipTo;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final name = shipTo['full_name'] ?? '';
    final parts = [
      shipTo['line1'] ?? '',
      shipTo['line2'] ?? '',
      shipTo['landmark'] ?? '',
      shipTo['city'] ?? '',
      '${shipTo['state'] ?? ''} ${shipTo['pincode'] ?? ''}'.trim(),
    ].where((s) => s.trim().isNotEmpty).join(', ');
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusXl)),
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Icon(LucideIcons.mapPin, size: 18, color: t.primary),
        const SizedBox(width: 10),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('Deliver to', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
          const SizedBox(height: 4),
          if (name.isNotEmpty) Text(name, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
          Text(parts, style: Tw.sm(color: t.inkSoft)),
          if ((shipTo['phone'] ?? '').isNotEmpty) Text(shipTo['phone']!, style: Tw.xs(color: t.inkFaint)),
        ])),
      ]),
    );
  }
}

class _SubOrderCard extends StatelessWidget {
  const _SubOrderCard({required this.sub, required this.canCancel, required this.onCancel});
  final SubOrderView sub;
  final bool canCancel;
  final VoidCallback onCancel;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final statusLabel = subStatusLabel[sub.status] ?? humanize(sub.status);
    return Container(
      decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusXl)),
      clipBehavior: Clip.antiAlias,
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Container(
          padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
          decoration: BoxDecoration(border: Border(bottom: BorderSide(color: t.line))),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              if (sub.seller != null) ...[
                Icon(LucideIcons.store, size: 14, color: t.primary),
                const SizedBox(width: 6),
                Expanded(child: Text('Sold by ${sub.seller!.str('name')}', style: Tw.sm(weight: Tw.semibold, color: t.ink))),
              ] else
                const Expanded(child: SizedBox.shrink()),
              StatusPill(status: sub.status, label: statusLabel),
            ]),
            if (sub.expectedDeliveryAt != null)
              Padding(
                padding: const EdgeInsets.only(top: 4),
                child: Row(children: [
                  Icon(LucideIcons.truck, size: 14, color: t.inkFaint),
                  const SizedBox(width: 6),
                  Text('Expected by ${date(sub.expectedDeliveryAt!)}', style: Tw.xs(color: t.inkSoft)),
                ]),
              ),
            if (sub.trackingNumber.isNotEmpty)
              Padding(
                padding: const EdgeInsets.only(top: 4),
                child: Row(children: [
                  Icon(LucideIcons.scanLine, size: 14, color: t.inkFaint),
                  const SizedBox(width: 6),
                  Text('${sub.courierName} · ${sub.trackingNumber}', style: Tw.xs(color: t.inkSoft)),
                ]),
              ),
          ]),
        ),
        for (var i = 0; i < sub.items.length; i++) ...[
          if (i > 0) Divider(height: 1, color: t.line),
          _OrderItemRow(item: sub.items[i]),
        ],
        if (sub.cancelledAt != null)
          Container(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
            color: t.buyLight.withValues(alpha: 0.4),
            child: Text(
              'Cancelled ${dateTime(sub.cancelledAt!)}${sub.cancelReason.isNotEmpty ? ' — ${sub.cancelReason}' : ''}',
              style: Tw.xs(color: t.buy),
            ),
          ),
        if (canCancel)
          Padding(
            padding: const EdgeInsets.all(12),
            child: PcButton.text('Cancel this package', variant: ButtonVariant.danger, size: ButtonSize.sm, onPressed: onCancel),
          ),
      ]),
    );
  }
}

class _OrderItemRow extends StatelessWidget {
  const _OrderItemRow({required this.item});
  final OrderItem item;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return GestureDetector(
      onTap: item.productSlug != null ? () => context.push('/p/${item.productSlug}') : null,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          ClipRRect(
            borderRadius: BorderRadius.circular(t.radiusLg),
            child: ProductImage(src: item.image, alt: item.title, width: 64, height: 64),
          ),
          const SizedBox(width: 12),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(item.title, maxLines: 2, overflow: TextOverflow.ellipsis, style: Tw.sm(weight: Tw.medium, color: t.ink)),
            if (item.variantLabel.isNotEmpty) Text(item.variantLabel, style: Tw.xs(color: t.inkFaint)),
            const SizedBox(height: 4),
            Row(children: [
              Text('Qty: ${item.qty}', style: Tw.xs(color: t.inkSoft)),
              const SizedBox(width: 8),
              Price(price: item.unitPrice, mrp: item.unitMrp, size: 'sm'),
            ]),
          ])),
        ]),
      ),
    );
  }
}

class _TimelineCard extends StatelessWidget {
  const _TimelineCard({required this.timeline});
  final List<Json> timeline;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusXl)),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text('TIMELINE', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
        const SizedBox(height: 12),
        for (var i = 0; i < timeline.length; i++) ...[
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Column(children: [
              Container(
                width: 10,
                height: 10,
                decoration: BoxDecoration(
                  color: i == 0 ? t.primary : t.line,
                  shape: BoxShape.circle,
                ),
              ),
              if (i < timeline.length - 1)
                Container(width: 2, height: 32, color: t.line),
            ]),
            const SizedBox(width: 12),
            Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(timeline[i].str('label'), style: Tw.sm(weight: i == 0 ? Tw.semibold : FontWeight.w400, color: t.ink)),
              if (timeline[i].str('at').isNotEmpty) Text(dateTime(timeline[i].str('at')), style: Tw.xs(color: t.inkSoft)),
              if (timeline[i].str('note').isNotEmpty) Text(timeline[i].str('note'), style: Tw.xs(color: t.inkFaint)),
              SizedBox(height: i < timeline.length - 1 ? 12 : 0),
            ])),
          ]),
        ],
      ]),
    );
  }
}
