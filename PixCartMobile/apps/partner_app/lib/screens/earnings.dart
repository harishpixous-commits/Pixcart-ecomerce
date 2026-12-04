import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _earningsProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/delivery/earnings'));
});

class EarningsScreen extends ConsumerWidget {
  const EarningsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final data = ref.watch(_earningsProvider);
    return PartnerBody(
      onRefresh: () async => ref.invalidate(_earningsProvider),
      children: [
        Text('Earnings', style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 4),
        data.when(
          data: (d) => _EarningsContent(data: d),
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 160)),
            SizedBox(height: 12),
            DelayedFallback(child: SkeletonBlock(height: 200)),
          ]),
          error: (_, _) => Text('Could not load earnings. Pull down to retry.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _EarningsContent extends StatelessWidget {
  const _EarningsContent({required this.data});
  final Json data;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final today = data.obj('today');
    final week = data.obj('week');
    final month = data.obj('month');
    final payouts = data.maps('recent_payouts');

    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      PcCard(
        padding: const EdgeInsets.all(20),
        child: Column(children: [
          Text('Today', style: Tw.sm(weight: Tw.semibold, color: t.inkSoft)),
          const SizedBox(height: 4),
          Text(rupees(today.integer('earned')), style: Tw.x3l(color: t.ink)),
          const SizedBox(height: 4),
          Text('${today.integer('trips')} ${today.integer('trips') == 1 ? 'trip' : 'trips'} · ${today.integer('hours')} hours online', style: Tw.sm(color: t.inkSoft)),
          const SizedBox(height: 16),
          Row(children: [
            Expanded(child: _PeriodCard(label: 'This week', amount: week.integer('earned'), trips: week.integer('trips'))),
            const SizedBox(width: 8),
            Expanded(child: _PeriodCard(label: 'This month', amount: month.integer('earned'), trips: month.integer('trips'))),
          ]),
        ]),
      ),
      const SizedBox(height: 8),
      _BreakdownCard(data: today),
      if (payouts.isNotEmpty) ...[
        const SizedBox(height: 16),
        Text('RECENT PAYOUTS', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
        const SizedBox(height: 8),
        for (final p in payouts) ...[
          PcCard(
            child: Row(children: [
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(p.str('period'), style: Tw.sm(weight: Tw.semibold, color: t.ink)),
                Text('${p.integer('trips')} trips', style: Tw.xs(color: t.inkSoft)),
              ])),
              Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
                Text(rupees(p.integer('amount')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
                StatusPill(status: p.str('status')),
              ]),
            ]),
          ),
          const SizedBox(height: 8),
        ],
      ],
    ]);
  }
}

class _PeriodCard extends StatelessWidget {
  const _PeriodCard({required this.label, required this.amount, required this.trips});
  final String label;
  final int amount;
  final int trips;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Container(
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: t.page, borderRadius: BorderRadius.circular(12)),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(label, style: Tw.xs(weight: Tw.medium, color: t.inkSoft)),
        Text(rupees(amount), style: Tw.lg(weight: Tw.bold, color: t.ink, display: true)),
        Text('$trips trips', style: Tw.xs(color: t.inkFaint)),
      ]),
    );
  }
}

class _BreakdownCard extends StatelessWidget {
  const _BreakdownCard({required this.data});
  final Json data;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return PcCard(
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text('Breakdown', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
        const SizedBox(height: 8),
        _Row(label: 'Delivery fee', amount: data.integer('delivery_fee')),
        _Row(label: 'Tips', amount: data.integer('tips')),
        _Row(label: 'Surge / bonus', amount: data.integer('bonus')),
        const Divider(height: 16),
        Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, children: [
          Text('Total', style: Tw.sm(weight: Tw.bold, color: t.ink)),
          Text(rupees(data.integer('earned')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
        ]),
      ]),
    );
  }
}

class _Row extends StatelessWidget {
  const _Row({required this.label, required this.amount});
  final String label;
  final int amount;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, children: [
        Text(label, style: Tw.sm(color: t.inkSoft)),
        Text(rupees(amount), style: Tw.sm(color: t.ink)),
      ]),
    );
  }
}
