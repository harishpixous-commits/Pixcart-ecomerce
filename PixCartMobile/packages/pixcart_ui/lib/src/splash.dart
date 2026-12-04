import 'package:material_ui/material_ui.dart';

class PcSplash extends StatelessWidget {
  const PcSplash({super.key, this.name = 'PixCart', this.subtitle});
  final String name;
  final String? subtitle;

  @override
  Widget build(BuildContext context) {
    const teal = Color(0xFF0B5563);
    const accent = Color(0xFFF5A524);
    return Directionality(
      textDirection: TextDirection.ltr,
      child: ColoredBox(
        color: Colors.white,
        child: Center(
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            Container(
              width: 80,
              height: 80,
              decoration: BoxDecoration(
                color: teal,
                borderRadius: BorderRadius.circular(20),
                boxShadow: const [BoxShadow(color: Color(0x280B5563), blurRadius: 24, offset: Offset(0, 8))],
              ),
              child: Center(
                child: Text(
                  name.isNotEmpty ? name[0].toUpperCase() : 'P',
                  style: const TextStyle(fontSize: 40, fontWeight: FontWeight.w700, color: Colors.white, decoration: TextDecoration.none),
                ),
              ),
            ),
            const SizedBox(height: 20),
            Text(
              name,
              style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w700, color: teal, decoration: TextDecoration.none, letterSpacing: -0.5),
            ),
            if (subtitle != null) ...[
              const SizedBox(height: 4),
              Text(
                subtitle!,
                style: const TextStyle(fontSize: 14, fontWeight: FontWeight.w500, color: teal, decoration: TextDecoration.none),
              ),
            ],
            const SizedBox(height: 32),
            const SizedBox(
              width: 24,
              height: 24,
              child: CircularProgressIndicator(strokeWidth: 2.5, color: accent),
            ),
            const SizedBox(height: 12),
            const Text(
              'Loading...',
              style: TextStyle(fontSize: 13, fontWeight: FontWeight.w400, color: Color(0xFF6B7280), decoration: TextDecoration.none),
            ),
          ]),
        ),
      ),
    );
  }
}
