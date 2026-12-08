import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:url_launcher/url_launcher.dart';

bool _isNewer(String latest, String current) {
  final a = latest.split('.').map((s) => int.tryParse(s) ?? 0).toList();
  final b = current.split('.').map((s) => int.tryParse(s) ?? 0).toList();
  for (var i = 0; i < 3; i++) {
    final va = i < a.length ? a[i] : 0;
    final vb = i < b.length ? b[i] : 0;
    if (va > vb) return true;
    if (va < vb) return false;
  }
  return false;
}

class UpdateChecker extends ConsumerStatefulWidget {
  const UpdateChecker({super.key, required this.child});
  final Widget child;

  @override
  ConsumerState<UpdateChecker> createState() => _UpdateCheckerState();
}

class _UpdateCheckerState extends ConsumerState<UpdateChecker> {
  bool _prompted = false;

  @override
  Widget build(BuildContext context) {
    if (!_prompted) {
      final site = ref.watch(siteValueProvider);
      final latest = site.app.str('version');
      final current = AppConfig.appVersion;
      if (latest.isNotEmpty && current.isNotEmpty && _isNewer(latest, current)) {
        _prompted = true;
        final apkUrl = site.app.str('android_apk_url');
        final playUrl = site.app.str('play_store_url');
        final url = playUrl.isNotEmpty ? playUrl : apkUrl;
        if (url.isNotEmpty) {
          WidgetsBinding.instance.addPostFrameCallback((_) {
            if (!mounted) return;
            showDialog<void>(
              context: context,
              builder: (ctx) => AlertDialog(
                title: const Text('Update Available'),
                content: Text('Version $latest is available. Update now for the latest features and fixes.'),
                actions: [
                  TextButton(onPressed: () => Navigator.pop(ctx), child: const Text('Later')),
                  FilledButton(
                    onPressed: () {
                      Navigator.pop(ctx);
                      launchUrl(Uri.parse(AppConfig.url(url)), mode: LaunchMode.externalApplication);
                    },
                    child: const Text('Update'),
                  ),
                ],
              ),
            );
          });
        }
      }
    }
    return widget.child;
  }
}
