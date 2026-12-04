import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

class TripScreen extends ConsumerStatefulWidget {
  const TripScreen({super.key, required this.id});
  final String id;

  @override
  ConsumerState<TripScreen> createState() => _TripScreenState();
}

class _TripScreenState extends ConsumerState<TripScreen> {
  Json? _trip;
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
      final data = asMap(await ref.read(apiProvider).getMap('/api/delivery/trips/${widget.id}'));
      setState(() { _trip = data; _loading = false; });
    } catch (e) {
      setState(() { _error = e is ApiError ? e.message : 'Could not load trip'; _loading = false; });
    }
  }

  Future<void> _advance(String action) async {
    setState(() { _busy = true; });
    try {
      final data = asMap(await ref.read(apiProvider).post('/api/delivery/trips/${widget.id}/$action'));
      setState(() { _trip = data; _busy = false; });
    } catch (e) {
      setState(() { _busy = false; });
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(content: Text(e is ApiError ? e.message : 'Action failed')),
        );
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    if (_loading) return const Center(child: SpinningLoader());
    if (_error != null) {
      return PartnerBody(children: [
        EmptyState(title: 'Trip not found', body: _error, action: PcButton.text('Go back', onPressed: () => context.pop())),
      ]);
    }
    final trip = _trip!;
    final status = trip.str('status');
    final pickup = trip.obj('pickup');
    final drop = trip.obj('drop');
    final payment = trip.str('payment');
    final codAmount = trip.integer('cod_amount');
    final earned = trip.integer('earned');
    final timeline = trip.maps('timeline');

    return PartnerBody(
      onRefresh: () async => _load(),
      children: [
        Row(children: [
          GestureDetector(onTap: () => context.pop(), child: Icon(LucideIcons.arrowLeft, size: 20, color: t.ink)),
          const SizedBox(width: 12),
          Expanded(child: Text(trip.str('order_number'), style: Tw.xl(color: t.ink))),
          StatusPill(status: status),
        ]),
        const SizedBox(height: 4),
        PcCard(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            _AddressBlock(icon: LucideIcons.store, label: 'Pickup', name: pickup.str('name'), address: pickup.str('address')),
            Padding(
              padding: const EdgeInsets.only(left: 14),
              child: Container(width: 2, height: 24, color: t.line),
            ),
            _AddressBlock(icon: LucideIcons.mapPin, label: 'Drop', name: drop.str('name'), address: '${drop.str('address')}, ${drop.str('city')} ${drop.str('pincode')}'.trim()),
          ]),
        ),
        Row(children: [
          Expanded(child: _DetailTile(label: 'Payment', value: payment == 'cod' ? 'Cash on delivery' : 'Prepaid')),
          if (payment == 'cod' && codAmount > 0)
            Expanded(child: _DetailTile(label: 'Collect', value: rupees(codAmount))),
          if (earned > 0)
            Expanded(child: _DetailTile(label: 'Earned', value: rupees(earned))),
        ]),
        if (_canAdvance(status)) ...[
          const SizedBox(height: 4),
          PcButton.text(
            _actionLabel(status),
            size: ButtonSize.lg,
            expand: true,
            loading: _busy,
            onPressed: _busy ? null : () => _advance(_actionPath(status)),
          ),
        ],
        if (timeline.isNotEmpty) ...[
          const SizedBox(height: 12),
          Text('TIMELINE', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
          const SizedBox(height: 8),
          for (final e in timeline) ...[
            Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Container(
                width: 8,
                height: 8,
                margin: const EdgeInsets.only(top: 6),
                decoration: BoxDecoration(color: t.primary, shape: BoxShape.circle),
              ),
              const SizedBox(width: 10),
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(e.str('label'), style: Tw.sm(weight: Tw.semibold, color: t.ink)),
                if (e.str('at').isNotEmpty) Text(e.str('at'), style: Tw.xs(color: t.inkSoft)),
              ])),
            ]),
            const SizedBox(height: 8),
          ],
        ],
      ],
    );
  }

  bool _canAdvance(String status) => const ['accepted', 'at_store', 'picked', 'on_the_way', 'reached'].contains(status);

  String _actionLabel(String status) => switch (status) {
    'accepted' => 'Reached the store',
    'at_store' => 'Picked up',
    'picked' => 'On the way',
    'on_the_way' => 'Reached customer',
    'reached' => 'Delivered',
    _ => status,
  };

  String _actionPath(String status) => switch (status) {
    'accepted' => 'at-store',
    'at_store' => 'picked',
    'picked' => 'on-the-way',
    'on_the_way' => 'reached',
    'reached' => 'delivered',
    _ => status,
  };
}

class _AddressBlock extends StatelessWidget {
  const _AddressBlock({required this.icon, required this.label, required this.name, required this.address});
  final IconData icon;
  final String label;
  final String name;
  final String address;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Container(
        width: 30,
        height: 30,
        decoration: BoxDecoration(color: t.primaryLight, shape: BoxShape.circle),
        alignment: Alignment.center,
        child: Icon(icon, size: 14, color: t.primary),
      ),
      const SizedBox(width: 10),
      Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(label, style: Tw.xs(weight: Tw.semibold, color: t.inkSoft)),
        Text(name, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
        if (address.isNotEmpty) Text(address, style: Tw.sm(color: t.inkSoft)),
      ])),
    ]);
  }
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
