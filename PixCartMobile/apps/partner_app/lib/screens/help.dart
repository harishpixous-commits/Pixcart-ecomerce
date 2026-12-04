import 'package:material_ui/material_ui.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

class HelpScreen extends StatelessWidget {
  const HelpScreen({super.key});

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return PartnerBody(children: [
      Text('Help and support', style: Tw.x2l(color: t.ink)),
      const SizedBox(height: 8),
      const _HelpTile(icon: LucideIcons.messageCircle, title: 'Chat with the delivery team', text: 'Get help with trips, payouts or account issues.'),
      const _HelpTile(icon: LucideIcons.phone, title: 'Call support', text: 'Speak to someone directly for urgent issues.'),
      const _HelpTile(icon: LucideIcons.bookOpen, title: 'FAQs', text: 'Common questions about deliveries, payments and more.'),
      const SizedBox(height: 16),
      PcCard(
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('Common topics', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
          const SizedBox(height: 12),
          const _TopicRow(label: 'How do I get more orders?'),
          const _TopicRow(label: 'When is my payout processed?'),
          const _TopicRow(label: 'How do cash-on-delivery orders work?'),
          const _TopicRow(label: 'I cannot go online'),
          const _TopicRow(label: 'Update my bank details'),
          const _TopicRow(label: 'Report a safety issue'),
        ]),
      ),
    ]);
  }
}

class _HelpTile extends StatelessWidget {
  const _HelpTile({required this.icon, required this.title, required this.text});
  final IconData icon;
  final String title;
  final String text;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: PcCard(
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
          Icon(LucideIcons.chevronRight, size: 16, color: t.inkFaint),
        ]),
      ),
    );
  }
}

class _TopicRow extends StatelessWidget {
  const _TopicRow({required this.label});
  final String label;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 6),
      child: Row(children: [
        Icon(LucideIcons.circleHelp, size: 16, color: t.primary),
        const SizedBox(width: 10),
        Expanded(child: Text(label, style: Tw.sm(color: t.ink))),
        Icon(LucideIcons.chevronRight, size: 14, color: t.inkFaint),
      ]),
    );
  }
}
