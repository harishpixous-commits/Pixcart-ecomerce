import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

class SellerProfileScreen extends ConsumerWidget {
  const SellerProfileScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final session = ref.watch(sessionProvider);
    final user = session.user;

    if (user == null) {
      return SellerBody(children: [
        const SizedBox(height: 40),
        const EmptyState(title: 'Not signed in', body: 'Sign in to view your seller profile.'),
        const SizedBox(height: 16),
        PcButton.text('Sign in', size: ButtonSize.lg, expand: true, onPressed: () => context.go('/login')),
      ]);
    }

    return SellerBody(children: [
      const SizedBox(height: 8),
      Center(child: Column(children: [
        Container(
          width: 72,
          height: 72,
          decoration: BoxDecoration(
            color: t.primaryLight,
            shape: BoxShape.circle,
          ),
          alignment: Alignment.center,
          child: user.raw.str('photo').isNotEmpty
              ? ClipOval(child: Image.network(user.raw.str('photo'), width: 72, height: 72, fit: BoxFit.cover))
              : Text(
                  user.name.isNotEmpty ? user.name[0].toUpperCase() : 'S',
                  style: Tw.x2l(weight: Tw.bold, color: t.primary),
                ),
        ),
        const SizedBox(height: 12),
        Text(user.name, style: Tw.xl(color: t.ink)),
        if ((user.phone ?? '').isNotEmpty)
          Text('+91 ${user.phone}', style: Tw.sm(color: t.inkSoft)),
        if ((user.email ?? '').isNotEmpty)
          Text(user.email!, style: Tw.sm(color: t.inkSoft)),
      ])),
      const SizedBox(height: 20),
      PcCard(
        child: Column(children: [
          _InfoRow(icon: LucideIcons.store, label: 'Store', value: user.seller?.displayName ?? 'Your store'),
          const Divider(height: 1),
          _InfoRow(icon: LucideIcons.mapPin, label: 'Location', value: user.raw.str('city').isNotEmpty ? user.raw.str('city') : '—'),
          const Divider(height: 1),
          _InfoRow(icon: LucideIcons.shieldCheck, label: 'KYC', value: user.seller?.status ?? 'pending'),
        ]),
      ),
      PcCard(
        child: Column(children: [
          _NavItem(icon: LucideIcons.bell, label: 'Notifications', onTap: () => context.push('/notifications')),
          const Divider(height: 1),
          _NavItem(icon: LucideIcons.helpCircle, label: 'Help & support', onTap: () => context.push('/help')),
          const Divider(height: 1),
          _NavItem(icon: LucideIcons.fileText, label: 'Terms & conditions', onTap: () {}),
        ]),
      ),
      const SizedBox(height: 8),
      PcButton.text(
        'Sign out',
        variant: ButtonVariant.danger,
        size: ButtonSize.lg,
        expand: true,
        onPressed: () async {
          await ref.read(sessionProvider.notifier).signOut();
          if (context.mounted) context.go('/login');
        },
      ),
      const SizedBox(height: 24),
    ]);
  }
}

class _InfoRow extends StatelessWidget {
  const _InfoRow({required this.icon, required this.label, required this.value});
  final IconData icon;
  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 12, horizontal: 4),
      child: Row(children: [
        Icon(icon, size: 18, color: t.inkSoft),
        const SizedBox(width: 12),
        Text(label, style: Tw.sm(color: t.inkSoft)),
        const Spacer(),
        Text(value, style: Tw.sm(weight: Tw.medium, color: t.ink)),
      ]),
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
      behavior: HitTestBehavior.opaque,
      child: Padding(
        padding: const EdgeInsets.symmetric(vertical: 12, horizontal: 4),
        child: Row(children: [
          Icon(icon, size: 18, color: t.inkSoft),
          const SizedBox(width: 12),
          Expanded(child: Text(label, style: Tw.sm(color: t.ink))),
          Icon(LucideIcons.chevronRight, size: 16, color: t.inkFaint),
        ]),
      ),
    );
  }
}
