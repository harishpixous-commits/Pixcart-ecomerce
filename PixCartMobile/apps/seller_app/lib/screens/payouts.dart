import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _payoutsProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/seller/payouts'));
});

class SellerPayoutsScreen extends ConsumerWidget {
  const SellerPayoutsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final data = ref.watch(_payoutsProvider);
    return SellerBody(
      onRefresh: () async => ref.invalidate(_payoutsProvider),
      children: [
        Text('Payouts', style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 4),
        data.when(
          data: (d) {
            final balance = d.integer('balance');
            final totalEarned = d.integer('total_earned');
            final totalPaid = d.integer('total_paid');
            final pending = d.integer('pending');
            final payouts = d.maps('payouts');

            return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Row(children: [
                Expanded(child: _StatCard(label: 'Balance', value: rupees(balance), color: t.primary)),
                const SizedBox(width: 8),
                Expanded(child: _StatCard(label: 'Total earned', value: rupees(totalEarned), color: t.success)),
              ]),
              const SizedBox(height: 8),
              Row(children: [
                Expanded(child: _StatCard(label: 'Paid out', value: rupees(totalPaid), color: t.ink)),
                const SizedBox(width: 8),
                Expanded(child: _StatCard(label: 'Pending', value: rupees(pending), color: t.accent)),
              ]),
              const SizedBox(height: 20),
              PcCard(
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text('Bank account', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
                  const SizedBox(height: 4),
                  if (d.str('bank_name').isNotEmpty) ...[
                    Text(d.str('bank_name'), style: Tw.sm(color: t.ink)),
                    Text('A/C: ${d.str('account_masked')}', style: Tw.sm(color: t.inkSoft)),
                    Text('IFSC: ${d.str('ifsc')}', style: Tw.xs(color: t.inkSoft)),
                  ] else
                    Text('No bank account linked.', style: Tw.sm(color: t.inkSoft)),
                  if (d.str('upi_id').isNotEmpty) ...[
                    const SizedBox(height: 6),
                    Text('UPI: ${d.str('upi_id')}', style: Tw.sm(color: t.inkSoft)),
                  ],
                ]),
              ),
              const SizedBox(height: 16),
              Text('Payout history', style: Tw.lg(color: t.ink)),
              const SizedBox(height: 8),
              if (payouts.isEmpty)
                const Padding(
                  padding: EdgeInsets.symmetric(vertical: 24),
                  child: EmptyState(title: 'No payouts yet', body: 'Your payout history will appear here.'),
                )
              else
                for (final p in payouts) ...[
                  PcCard(
                    child: Row(children: [
                      Container(
                        width: 40,
                        height: 40,
                        decoration: BoxDecoration(
                          color: p.str('status') == 'paid' ? t.successLight : t.accentLight,
                          borderRadius: BorderRadius.circular(10),
                        ),
                        alignment: Alignment.center,
                        child: Icon(
                          p.str('status') == 'paid' ? LucideIcons.checkCircle : LucideIcons.clock,
                          size: 20,
                          color: p.str('status') == 'paid' ? t.success : t.accent,
                        ),
                      ),
                      const SizedBox(width: 12),
                      Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                        Row(children: [
                          Text(rupees(p.integer('amount')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
                          const SizedBox(width: 6),
                          StatusPill(status: p.str('status')),
                        ]),
                        Text(p.str('date'), style: Tw.xs(color: t.inkSoft)),
                        if (p.str('reference').isNotEmpty)
                          Text('Ref: ${p.str('reference')}', style: Tw.xs(color: t.inkFaint)),
                      ])),
                    ]),
                  ),
                  const SizedBox(height: 8),
                ],
            ]);
          },
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 80)),
            SizedBox(height: 8),
            DelayedFallback(child: SkeletonBlock(height: 80)),
            SizedBox(height: 8),
            DelayedFallback(child: SkeletonBlock(height: 120)),
          ]),
          error: (_, _) => Text('Could not load payout details.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _StatCard extends StatelessWidget {
  const _StatCard({required this.label, required this.value, required this.color});
  final String label;
  final String value;
  final Color color;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Container(
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(
        color: Colors.white,
        borderRadius: BorderRadius.circular(t.radiusLg),
        boxShadow: cardShadow(t),
      ),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(label, style: Tw.xs(color: t.inkSoft)),
        const SizedBox(height: 4),
        Text(value, style: Tw.xl(weight: Tw.bold, color: color)),
      ]),
    );
  }
}
