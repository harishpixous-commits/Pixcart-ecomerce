import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _historyProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/delivery/trips', query: {'page_size': 20}));
});

class HistoryScreen extends ConsumerWidget {
  const HistoryScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final data = ref.watch(_historyProvider);
    return PartnerBody(
      onRefresh: () async => ref.invalidate(_historyProvider),
      children: [
        Text('Trip history', style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 4),
        data.when(
          data: (d) {
            final items = d.maps('items');
            if (items.isEmpty) {
              return const Padding(
                padding: EdgeInsets.symmetric(vertical: 40),
                child: EmptyState(title: 'No trips yet', body: 'Your completed deliveries will show here.'),
              );
            }
            return Column(children: [
              for (final trip in items) ...[
                _TripRow(trip: trip),
                const SizedBox(height: 8),
              ],
              if (d.integer('total') > items.length)
                Text('${d.integer('total') - items.length} more trips', textAlign: TextAlign.center, style: Tw.sm(color: t.inkSoft)),
            ]);
          },
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 80)),
            SizedBox(height: 8),
            DelayedFallback(child: SkeletonBlock(height: 80)),
            SizedBox(height: 8),
            DelayedFallback(child: SkeletonBlock(height: 80)),
          ]),
          error: (_, _) => Text('Could not load. Pull down to retry.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _TripRow extends StatelessWidget {
  const _TripRow({required this.trip});
  final Json trip;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final status = trip.str('status');
    final earnedPaise = trip.integer('earned');
    return GestureDetector(
      onTap: () => context.push('/trips/${trip.str('id')}'),
      child: PcCard(
        child: Row(children: [
          Container(
            width: 40,
            height: 40,
            decoration: BoxDecoration(
              color: status == 'delivered' ? t.successLight : status == 'cancelled' ? t.buyLight : t.page,
              borderRadius: BorderRadius.circular(12),
            ),
            alignment: Alignment.center,
            child: Icon(
              status == 'delivered' ? LucideIcons.check : status == 'cancelled' ? LucideIcons.x : LucideIcons.package,
              size: 18,
              color: status == 'delivered' ? t.success : status == 'cancelled' ? t.buy : t.inkSoft,
            ),
          ),
          const SizedBox(width: 12),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Text(trip.str('order_number'), style: Tw.sm(weight: Tw.semibold, color: t.ink)),
              const SizedBox(width: 8),
              StatusPill(status: status),
            ]),
            Text(trip.str('completed_at').isNotEmpty ? trip.str('completed_at') : trip.str('created_at'), style: Tw.xs(color: t.inkSoft)),
          ])),
          if (earnedPaise > 0) Text(rupees(earnedPaise), style: Tw.sm(weight: Tw.bold, color: t.ink)),
          const SizedBox(width: 4),
          Icon(LucideIcons.chevronRight, size: 16, color: t.inkFaint),
        ]),
      ),
    );
  }
}
