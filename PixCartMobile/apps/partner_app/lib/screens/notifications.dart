import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _notificationsProvider = FutureProvider.autoDispose<List<Json>>((ref) async {
  final r = await ref.read(apiProvider).getMap('/api/delivery/notifications');
  return asMap(r).maps('items');
});

class NotificationsScreen extends ConsumerWidget {
  const NotificationsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final data = ref.watch(_notificationsProvider);
    return PartnerBody(
      onRefresh: () async => ref.invalidate(_notificationsProvider),
      children: [
        Text('Notifications', style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 4),
        data.when(
          data: (items) {
            if (items.isEmpty) {
              return const Padding(
                padding: EdgeInsets.symmetric(vertical: 40),
                child: EmptyState(title: 'No notifications', body: 'Messages from the delivery team and system alerts appear here.'),
              );
            }
            return Column(children: [
              for (final n in items) ...[
                _NotificationCard(notification: n),
                const SizedBox(height: 8),
              ],
            ]);
          },
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 72)),
            SizedBox(height: 8),
            DelayedFallback(child: SkeletonBlock(height: 72)),
          ]),
          error: (_, _) => Text('Could not load. Pull down to retry.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _NotificationCard extends StatelessWidget {
  const _NotificationCard({required this.notification});
  final Json notification;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final read = notification.flag('read');
    return PcCard(
      color: read ? Colors.white : t.primaryLight,
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Container(
          width: 36,
          height: 36,
          decoration: BoxDecoration(color: read ? t.page : Colors.white, borderRadius: BorderRadius.circular(10)),
          alignment: Alignment.center,
          child: Icon(_icon(notification.str('kind')), size: 18, color: t.primary),
        ),
        const SizedBox(width: 12),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(notification.str('title'), style: Tw.sm(weight: read ? Tw.medium : Tw.semibold, color: t.ink)),
          if (notification.str('body').isNotEmpty)
            Text(notification.str('body'), maxLines: 2, overflow: TextOverflow.ellipsis, style: Tw.sm(color: t.inkSoft)),
          if (notification.str('created_at').isNotEmpty)
            Text(notification.str('created_at'), style: Tw.xs(color: t.inkFaint)),
        ])),
      ]),
    );
  }

  IconData _icon(String kind) => switch (kind) {
    'trip' => LucideIcons.package,
    'payout' => LucideIcons.indianRupee,
    'approval' => LucideIcons.badgeCheck,
    'alert' => LucideIcons.triangleAlert,
    _ => LucideIcons.bell,
  };
}
