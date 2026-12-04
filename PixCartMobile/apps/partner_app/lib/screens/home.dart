import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _feedProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/delivery/feed'));
});

String _greeting() {
  final h = DateTime.now().hour;
  return h < 12 ? 'Good morning' : h < 17 ? 'Good afternoon' : 'Good evening';
}

class PartnerHomeScreen extends ConsumerWidget {
  const PartnerHomeScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final session = ref.watch(sessionProvider);
    if (!session.signedIn) {
      return _GuestHome();
    }
    final feed = ref.watch(_feedProvider);
    return PartnerBody(
      onRefresh: () async => ref.invalidate(_feedProvider),
      children: [
        feed.when(
          data: (data) => _PartnerDashboard(data: data),
          loading: () => const _DashboardSkeleton(),
          error: (_, _) => PcCard(
            child: Text('Could not load. Pull down to retry.', style: Tw.body(color: t.inkSoft)),
          ),
        ),
      ],
    );
  }
}

class _GuestHome extends StatelessWidget {
  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return PartnerBody(children: [
      Container(
        decoration: BoxDecoration(
          gradient: LinearGradient(
            begin: Alignment.topLeft,
            end: Alignment.bottomRight,
            colors: [t.primary, t.primaryDark],
          ),
          borderRadius: BorderRadius.circular(t.radiusXl),
        ),
        padding: const EdgeInsets.all(24),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Container(
            width: 48,
            height: 48,
            decoration: BoxDecoration(color: Colors.white.withValues(alpha: 0.15), borderRadius: BorderRadius.circular(16)),
            alignment: Alignment.center,
            child: const Icon(LucideIcons.bike, size: 28, color: Colors.white),
          ),
          const SizedBox(height: 16),
          Text('Become a delivery partner', style: Tw.x2l(color: Colors.white)),
          const SizedBox(height: 4),
          Text('Earn on your schedule. Register in 5 minutes.', style: Tw.sm(color: Colors.white.withValues(alpha: 0.8))),
          const SizedBox(height: 20),
          Row(children: [
            PcButton.text('Register now', variant: ButtonVariant.outlineLight, size: ButtonSize.lg, onPressed: () => context.go('/register')),
            const SizedBox(width: 12),
            PcButton.text('Sign in', variant: ButtonVariant.ghost, onPressed: () => context.go('/login')),
          ]),
        ]),
      ),
      const SizedBox(height: 8),
      const _InfoCard(icon: LucideIcons.clock, title: 'Flexible hours', text: 'Go online when you want. No fixed shifts.'),
      const _InfoCard(icon: LucideIcons.indianRupee, title: 'Weekly payouts', text: 'Earnings paid to your bank every week.'),
      const _InfoCard(icon: LucideIcons.mapPin, title: 'Deliver nearby', text: 'Get orders near you. Short trips, more runs.'),
    ]);
  }
}

class _InfoCard extends StatelessWidget {
  const _InfoCard({required this.icon, required this.title, required this.text});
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

class _PartnerDashboard extends StatelessWidget {
  const _PartnerDashboard({required this.data});
  final Json data;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final today = data.obj('today');
    final active = data.maps('active');
    final isOnline = data.flag('is_online');
    final name = data.str('name');
    final firstName = name.trim().split(' ').first;
    final cashInHand = data.integer('cash_in_hand');
    final cashLimit = data.integer('cash_limit');
    final overLimit = cashLimit > 0 && cashInHand > cashLimit;

    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      PcCard(
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${_greeting()},', style: Tw.sm(color: t.inkSoft)),
          Text(firstName, style: Tw.x2l(color: t.ink)),
          const SizedBox(height: 4),
          Text(data.str('zone_name').isNotEmpty ? data.str('zone_name') : 'Delivery area not set yet', style: Tw.sm(color: t.inkSoft)),
          const SizedBox(height: 16),
          _OnlineToggle(isOnline: isOnline),
          const SizedBox(height: 16),
          Row(children: [
            Expanded(child: _StatTile(icon: LucideIcons.package, label: 'Delivered', value: '${today.integer('trips')}')),
            const SizedBox(width: 8),
            Expanded(child: _StatTile(icon: LucideIcons.indianRupee, label: 'Earned', value: rupees(today.integer('earned')))),
            const SizedBox(width: 8),
            Expanded(child: _StatTile(icon: LucideIcons.banknote, label: 'Cash', value: rupees(cashInHand), warn: overLimit)),
          ]),
        ]),
      ),
      if (overLimit) ...[
        const SizedBox(height: 12),
        Container(
          padding: const EdgeInsets.all(12),
          decoration: BoxDecoration(color: t.buyLight, borderRadius: BorderRadius.circular(t.radiusLg)),
          child: Row(children: [
            Icon(LucideIcons.triangleAlert, size: 16, color: t.buy),
            const SizedBox(width: 8),
            Expanded(child: Text(
              'You hold ${rupees(cashInHand)} in cash, above the ${rupees(cashLimit)} limit. Deposit it to keep getting COD orders.',
              style: Tw.sm(color: t.buy),
            )),
          ]),
        ),
      ],
      if (active.isNotEmpty) ...[
        const SizedBox(height: 16),
        Text('IN PROGRESS (${active.length})', style: Tw.xs(weight: Tw.bold, color: t.inkSoft).copyWith(letterSpacing: 1.2)),
        const SizedBox(height: 8),
        for (final trip in active) ...[
          _ActiveTripCard(trip: trip),
          const SizedBox(height: 8),
        ],
      ],
      if (active.isEmpty && isOnline) ...[
        const SizedBox(height: 16),
        Container(
          padding: const EdgeInsets.symmetric(vertical: 40, horizontal: 24),
          decoration: BoxDecoration(
            gradient: LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight, colors: [t.primary, t.primaryDark]),
            borderRadius: BorderRadius.circular(t.radiusXl),
          ),
          child: Column(children: [
            const Icon(LucideIcons.radar, size: 48, color: Colors.white),
            const SizedBox(height: 12),
            Text('Looking for deliveries near you', style: Tw.xl(color: Colors.white)),
            const SizedBox(height: 4),
            Text('Keep the app open. A new request pops up with a sound.', textAlign: TextAlign.center, style: Tw.sm(color: Colors.white.withValues(alpha: 0.8))),
          ]),
        ),
      ],
      if (!isOnline && active.isEmpty) ...[
        const SizedBox(height: 16),
        PcCard(
          child: Column(children: [
            Text('You are offline', style: Tw.xl(color: t.ink)),
            const SizedBox(height: 4),
            Text('Go online to start getting delivery requests.', textAlign: TextAlign.center, style: Tw.body(color: t.inkSoft)),
          ]),
        ),
      ],
      const SizedBox(height: 16),
      const Row(children: [
        Expanded(child: _TipCard(icon: LucideIcons.navigation, title: 'Location', text: 'Shared only while you are online or on a trip.')),
        SizedBox(width: 8),
        Expanded(child: _TipCard(icon: LucideIcons.volume2, title: 'Sound on', text: 'Keep your volume up so you hear new requests.')),
      ]),
    ]);
  }
}

class _OnlineToggle extends StatelessWidget {
  const _OnlineToggle({required this.isOnline});
  final bool isOnline;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
      decoration: BoxDecoration(
        color: isOnline ? t.successLight : t.page,
        borderRadius: BorderRadius.circular(t.radiusLg),
        border: Border.all(color: isOnline ? t.success : t.line),
      ),
      child: Row(children: [
        Container(
          width: 12,
          height: 12,
          decoration: BoxDecoration(
            color: isOnline ? t.success : t.inkFaint,
            shape: BoxShape.circle,
          ),
        ),
        const SizedBox(width: 10),
        Text(isOnline ? 'You are online' : 'You are offline',
            style: Tw.sm(weight: Tw.semibold, color: isOnline ? t.success : t.inkSoft)),
        const Spacer(),
        Text(isOnline ? 'Go offline' : 'Go online',
            style: Tw.sm(weight: Tw.semibold, color: t.primary)),
      ]),
    );
  }
}

class _StatTile extends StatelessWidget {
  const _StatTile({required this.icon, required this.label, required this.value, this.warn = false});
  final IconData icon;
  final String label;
  final String value;
  final bool warn;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 12),
      decoration: BoxDecoration(
        color: warn ? t.buyLight : t.page,
        borderRadius: BorderRadius.circular(16),
      ),
      child: Column(children: [
        Icon(icon, size: 16, color: warn ? t.buy : t.primary),
        const SizedBox(height: 4),
        Text(value, style: Tw.lg(weight: Tw.bold, color: warn ? t.buy : t.ink, display: true)),
        Text(label.toUpperCase(), style: TextStyle(fontSize: 11, fontWeight: FontWeight.w600, letterSpacing: 0.5, color: t.inkFaint)),
      ]),
    );
  }
}

class _ActiveTripCard extends StatelessWidget {
  const _ActiveTripCard({required this.trip});
  final Json trip;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final status = trip.str('status');
    final orderNumber = trip.str('order_number');
    final pickup = trip.obj('pickup');
    final drop = trip.obj('drop');
    final toStore = ['accepted', 'at_store'].contains(status);

    return GestureDetector(
      onTap: () => context.push('/trips/${trip.str('id')}'),
      child: PcCard(
        child: Row(children: [
          Container(
            width: 48,
            height: 48,
            decoration: BoxDecoration(
              color: toStore ? t.accentLight : t.buyLight,
              borderRadius: BorderRadius.circular(16),
            ),
            alignment: Alignment.center,
            child: Icon(toStore ? LucideIcons.store : LucideIcons.mapPin, size: 24, color: toStore ? const Color(0xFF8A5A00) : t.buy),
          ),
          const SizedBox(width: 12),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Text(orderNumber, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
              const SizedBox(width: 8),
              StatusPill(status: status),
            ]),
            Text(
              toStore ? 'Go to ${pickup.str('name')}' : 'Deliver to ${drop.str('name')}',
              style: Tw.sm(weight: Tw.semibold, color: t.primary),
            ),
            Text(
              toStore ? pickup.str('name') : '${drop.str('name')}, ${drop.str('city')} ${drop.str('pincode')}'.trim(),
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              style: Tw.sm(color: t.inkSoft),
            ),
          ])),
          Icon(LucideIcons.chevronRight, size: 20, color: t.inkFaint),
        ]),
      ),
    );
  }
}

class _TipCard extends StatelessWidget {
  const _TipCard({required this.icon, required this.title, required this.text});
  final IconData icon;
  final String title;
  final String text;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return PcCard(
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Container(
          width: 36,
          height: 36,
          decoration: BoxDecoration(color: t.primaryLight, borderRadius: BorderRadius.circular(10)),
          alignment: Alignment.center,
          child: Icon(icon, size: 18, color: t.primary),
        ),
        const SizedBox(height: 8),
        Text(title, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
        Text(text, style: Tw.xs(color: t.inkSoft)),
      ]),
    );
  }
}

class _DashboardSkeleton extends StatelessWidget {
  const _DashboardSkeleton();

  @override
  Widget build(BuildContext context) {
    return const Column(children: [
      DelayedFallback(child: SkeletonBlock(height: 240)),
      SizedBox(height: 12),
      DelayedFallback(child: SkeletonBlock(height: 160)),
    ]);
  }
}
