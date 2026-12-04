import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _profileProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/delivery/me'));
});

class ProfileScreen extends ConsumerWidget {
  const ProfileScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final data = ref.watch(_profileProvider);
    return PartnerBody(
      onRefresh: () async => ref.invalidate(_profileProvider),
      children: [
        Text('Profile', style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 4),
        data.when(
          data: (d) => _ProfileContent(data: d, ref: ref),
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 200)),
          ]),
          error: (_, _) => Text('Could not load profile. Pull down to retry.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _ProfileContent extends StatelessWidget {
  const _ProfileContent({required this.data, required this.ref});
  final Json data;
  final WidgetRef ref;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final photo = data.str('photo');
    final name = data.str('name');
    final phone = data.str('phone');
    final city = data.str('city');
    final vehicleType = data.str('vehicle_type');
    final vehicleNo = data.str('vehicle_no');
    final zone = data.objOrNull('zone');
    final kycStatus = data.str('kyc_status');
    final isActive = data.flag('is_active', true);

    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      PcCard(
        child: Column(children: [
          if (photo.isNotEmpty)
            Container(
              width: 80,
              height: 80,
              decoration: BoxDecoration(
                shape: BoxShape.circle,
                image: DecorationImage(image: NetworkImage(mediaUrl(photo)), fit: BoxFit.cover),
              ),
            )
          else
            Container(
              width: 80,
              height: 80,
              decoration: BoxDecoration(color: t.primaryLight, shape: BoxShape.circle),
              alignment: Alignment.center,
              child: Text(name.isNotEmpty ? name[0].toUpperCase() : '?', style: Tw.x3l(color: t.primary)),
            ),
          const SizedBox(height: 12),
          Text(name, style: Tw.xl(color: t.ink)),
          Text(phone, style: Tw.sm(color: t.inkSoft)),
          const SizedBox(height: 8),
          Row(mainAxisAlignment: MainAxisAlignment.center, children: [
            StatusPill(status: kycStatus),
            if (!isActive) ...[const SizedBox(width: 8), const Pill('Inactive', tone: PillTone.red)],
          ]),
        ]),
      ),
      const SizedBox(height: 4),
      _InfoRow(label: 'City', value: city),
      if (zone != null) _InfoRow(label: 'Zone', value: '${zone.str('name')}, ${zone.str('city')}'),
      _InfoRow(label: 'Vehicle', value: '${vehicleType.isNotEmpty ? vehicleType[0].toUpperCase() + vehicleType.substring(1) : 'Not set'}${vehicleNo.isNotEmpty ? ' · $vehicleNo' : ''}'),
      if (data.obj('bank').flag('set'))
        _InfoRow(label: 'Payout', value: data.obj('bank').str('account_last4').isNotEmpty
            ? 'Bank ····${data.obj('bank').str('account_last4')} (${data.obj('bank').str('ifsc')})'
            : 'UPI ${data.obj('bank').str('upi')}'),
      const SizedBox(height: 16),
      _NavItem(icon: LucideIcons.bell, label: 'Notifications', onTap: () => context.go('/notifications')),
      _NavItem(icon: LucideIcons.circleHelp, label: 'Help and support', onTap: () => context.go('/help')),
      const SizedBox(height: 16),
      PcButton.text('Sign out', variant: ButtonVariant.danger, expand: true, onPressed: () async {
        await ref.read(sessionProvider.notifier).signOut();
        if (context.mounted) context.go('/');
      }),
    ]);
  }
}

class _InfoRow extends StatelessWidget {
  const _InfoRow({required this.label, required this.value});
  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 6),
      child: PcCard(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
        child: Row(children: [
          Expanded(child: Text(label, style: Tw.sm(color: t.inkSoft))),
          Text(value, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
        ]),
      ),
    );
  }
}

class _NavItem extends StatelessWidget {
  const _NavItem({required this.icon, required this.label, required this.onTap});
  final IconData icon;
  final String label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return GestureDetector(
      onTap: onTap,
      child: Container(
        margin: const EdgeInsets.only(bottom: 4),
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
        decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusLg), boxShadow: shadowSm),
        child: Row(children: [
          Icon(icon, size: 18, color: t.ink),
          const SizedBox(width: 12),
          Expanded(child: Text(label, style: Tw.sm(weight: Tw.medium, color: t.ink))),
          Icon(LucideIcons.chevronRight, size: 16, color: t.inkFaint),
        ]),
      ),
    );
  }
}
