import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import 'screens/help.dart';
import 'screens/home.dart';
import 'screens/login.dart';
import 'screens/notifications.dart';
import 'screens/order.dart';
import 'screens/orders.dart';
import 'screens/payouts.dart';
import 'screens/product.dart';
import 'screens/products.dart';
import 'screens/profile.dart';
import 'shell/frame.dart';

const signedInOnly = ['/orders', '/products', '/payouts', '/profile'];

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
    errorBuilder: (context, state) => SellerFrame(child: NotFoundScreen(path: state.uri.path)),
    routes: [
      ShellRoute(
        builder: (context, state, child) => SellerFrame(child: child),
        routes: [
          GoRoute(path: '/', pageBuilder: (c, s) => page(s, const SellerHomeScreen())),
          GoRoute(path: '/login', pageBuilder: (c, s) => page(s, const SellerLoginScreen())),
          GoRoute(path: '/orders', pageBuilder: (c, s) => page(s, const SellerOrdersScreen())),
          GoRoute(path: '/orders/:id', pageBuilder: (c, s) => page(s, SellerOrderScreen(id: s.pathParameters['id']!))),
          GoRoute(path: '/products', pageBuilder: (c, s) => page(s, const SellerProductsScreen())),
          GoRoute(path: '/products/:id', pageBuilder: (c, s) => page(s, SellerProductScreen(id: s.pathParameters['id']!))),
          GoRoute(path: '/payouts', pageBuilder: (c, s) => page(s, const SellerPayoutsScreen())),
          GoRoute(path: '/profile', pageBuilder: (c, s) => page(s, const SellerProfileScreen())),
          GoRoute(path: '/notifications', pageBuilder: (c, s) => page(s, const SellerNotificationsScreen())),
          GoRoute(path: '/help', pageBuilder: (c, s) => page(s, const SellerHelpScreen())),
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
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: EmptyState(
          title: 'Page not found',
          body: 'There is nothing at $path.',
          action: PcButton.text('Go home', onPressed: () => context.go('/')),
        ),
      ),
    );
  }
}
