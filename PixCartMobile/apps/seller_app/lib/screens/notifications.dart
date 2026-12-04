import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _notificationsProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/seller/notifications'));
});

class SellerNotificationsScreen extends ConsumerWidget {
  const SellerNotificationsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final data = ref.watch(_notificationsProvider);
    return SellerBody(
      onRefresh: () async => ref.invalidate(_notificationsProvider),
      children: [
        Row(children: [
          GestureDetector(onTap: () => context.pop(), child: Icon(LucideIcons.arrowLeft, size: 20, color: t.ink)),
          const SizedBox(width: 12),
          Text('Notifications', style: Tw.x2l(color: t.ink)),
        ]),
        const SizedBox(height: 4),
        data.when(
          data: (d) {
            final items = d.maps('items');
            if (items.isEmpty) {
              return const Padding(
                padding: EdgeInsets.symmetric(vertical: 40),
                child: EmptyState(title: 'All caught up', body: 'No notifications right now.'),
              );
            }
            return Column(children: [
              for (final n in items) ...[
                _NoteRow(note: n),
                const SizedBox(height: 6),
              ],
            ]);
          },
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 64)),
            SizedBox(height: 6),
            DelayedFallback(child: SkeletonBlock(height: 64)),
          ]),
          error: (_, _) => Text('Could not load notifications.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _NoteRow extends StatelessWidget {
  const _NoteRow({required this.note});
  final Json note;

  IconData _icon(String type) => switch (type) {
    'order' => LucideIcons.package,
    'payout' => LucideIcons.banknote,
    'product' => LucideIcons.tag,
    'promo' => LucideIcons.megaphone,
    _ => LucideIcons.bell,
  };

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final read = note.flag('read');
    return Container(
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(
        color: read ? Colors.white : t.primaryLight,
        borderRadius: BorderRadius.circular(t.radiusLg),
        boxShadow: cardShadow(t),
      ),
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Icon(_icon(note.str('type')), size: 20, color: read ? t.inkSoft : t.primary),
        const SizedBox(width: 12),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(note.str('title'), style: Tw.sm(weight: read ? FontWeight.w400 : Tw.semibold, color: t.ink)),
          if (note.str('body').isNotEmpty)
            Text(note.str('body'), maxLines: 2, overflow: TextOverflow.ellipsis, style: Tw.xs(color: t.inkSoft)),
          Text(note.str('time'), style: Tw.xs(color: t.inkFaint)),
        ])),
      ]),
    );
  }
}
