import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import 'screens/earnings.dart';
import 'screens/help.dart';
import 'screens/history.dart';
import 'screens/home.dart';
import 'screens/login.dart';
import 'screens/notifications.dart';
import 'screens/profile.dart';
import 'screens/register.dart';
import 'screens/trip.dart';
import 'shell/frame.dart';

const signedInOnly = ['/earnings', '/history', '/notifications', '/profile', '/trips'];

bool needsSignIn(String path) => signedInOnly.any((p) => path == p || path.startsWith('$p/'));

GoRouter createRouter(Ref ref, {String initialLocation = '/'}) {
  final session = ValueNotifier<SessionState>(ref.read(sessionProvider));
  ref.listen(sessionProvider, (_, s) => session.value = s);
  ref.onDispose(session.dispose);
  Page<void> page(GoRouterState s, Widget child) => NoTransitionPage(key: s.pageKey, child: child);
  return GoRouter(
    initialLocation: initialLocation,
    refreshListenable: session,
    redirect: (context, state) {
      final s = session.value;
      if (!s.ready) return null;
      if (s.user == null && needsSignIn(state.uri.path)) {
        return '/login?next=${Uri.encodeComponent(state.uri.toString())}';
      }
      return null;
    },
    errorBuilder: (context, state) => PartnerFrame(child: NotFoundScreen(path: state.uri.path)),
    routes: [
      ShellRoute(
        builder: (context, state, child) => PartnerFrame(child: child),
        routes: [
          GoRoute(path: '/', pageBuilder: (c, s) => page(s, const PartnerHomeScreen())),
          GoRoute(path: '/login', pageBuilder: (c, s) => page(s, const PartnerLoginScreen())),
          GoRoute(path: '/register', pageBuilder: (c, s) => page(s, const RegisterScreen())),
          GoRoute(path: '/earnings', pageBuilder: (c, s) => page(s, const EarningsScreen())),
          GoRoute(path: '/history', pageBuilder: (c, s) => page(s, const HistoryScreen())),
          GoRoute(path: '/trips/:id', pageBuilder: (c, s) => page(s, TripScreen(id: s.pathParameters['id']!))),
          GoRoute(path: '/notifications', pageBuilder: (c, s) => page(s, const NotificationsScreen())),
          GoRoute(path: '/profile', pageBuilder: (c, s) => page(s, const ProfileScreen())),
          GoRoute(path: '/help', pageBuilder: (c, s) => page(s, const HelpScreen())),
        ],
      ),
    ],
  );
}

final initialLocationProvider = Provider<String>((ref) => '/');

final routerProvider = Provider<GoRouter>((ref) {
  final r = createRouter(ref, initialLocation: ref.read(initialLocationProvider));
  ref.onDispose(r.dispose);
  return r;
});

class NotFoundScreen extends StatelessWidget {
  const NotFoundScreen({super.key, required this.path});
  final String path;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: EmptyState(
          title: "Page not found",
          body: 'There is nothing at $path.',
          action: PcButton.text('Go home', onPressed: () => context.go('/')),
        ),
      ),
    );
  }
}
