import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

class SellerHelpScreen extends StatelessWidget {
  const SellerHelpScreen({super.key});

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return SellerBody(children: [
      Row(children: [
        GestureDetector(onTap: () => context.pop(), child: Icon(LucideIcons.arrowLeft, size: 20, color: t.ink)),
        const SizedBox(width: 12),
        Text('Help & support', style: Tw.x2l(color: t.ink)),
      ]),
      const SizedBox(height: 12),
      Row(children: [
        Expanded(child: _HelpTile(icon: LucideIcons.messageCircle, label: 'Chat', sub: 'Talk to us', color: t.primary)),
        const SizedBox(width: 10),
        Expanded(child: _HelpTile(icon: LucideIcons.phone, label: 'Call', sub: 'Seller support', color: t.success)),
        const SizedBox(width: 10),
        Expanded(child: _HelpTile(icon: LucideIcons.bookOpen, label: 'FAQs', sub: 'Common queries', color: t.accent)),
      ]),
      const SizedBox(height: 20),
      Text('Common topics', style: Tw.lg(color: t.ink)),
      const SizedBox(height: 8),
      for (final topic in _topics) ...[
        PcCard(
          child: Row(children: [
            Icon(topic.$2, size: 18, color: t.inkSoft),
            const SizedBox(width: 12),
            Expanded(child: Text(topic.$1, style: Tw.sm(color: t.ink))),
            Icon(LucideIcons.chevronRight, size: 16, color: t.inkFaint),
          ]),
        ),
        const SizedBox(height: 6),
      ],
    ]);
  }
}

const _topics = [
  ('How do I list a new product?', LucideIcons.tag),
  ('Managing orders and returns', LucideIcons.package),
  ('Understanding payouts and fees', LucideIcons.banknote),
  ('Shipping and delivery setup', LucideIcons.truck),
  ('Account and KYC verification', LucideIcons.shieldCheck),
  ('Promotions and discounts', LucideIcons.percent),
];

class _HelpTile extends StatelessWidget {
  const _HelpTile({required this.icon, required this.label, required this.sub, required this.color});
  final IconData icon;
  final String label;
  final String sub;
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
      child: Column(children: [
        Container(
          width: 44,
          height: 44,
          decoration: BoxDecoration(color: color.withValues(alpha: 0.1), borderRadius: BorderRadius.circular(12)),
          alignment: Alignment.center,
          child: Icon(icon, size: 22, color: color),
        ),
        const SizedBox(height: 8),
        Text(label, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
        Text(sub, style: Tw.xs(color: t.inkSoft)),
      ]),
    );
  }
}
