// Opening the website's links inside the app: paths the app has a screen for go through the router; other shop
// pages (help, deals, policies...) open on the website (SITE_URL) in the in-app browser.

import 'package:flutter/widgets.dart';
import 'package:go_router/go_router.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:url_launcher/url_launcher.dart';

/// The website's origin for pages the app does not have yet (`--dart-define=SITE_URL=https://...`).
const siteUrl = String.fromEnvironment('SITE_URL');
const _siteHost = String.fromEnvironment('SITE_HOST');

/// The paths the app has screens for (go_router routes mirror the website's URLs).
final _appPaths = <RegExp>[
  RegExp(r'^/$'),
  RegExp(r'^/(login|signup|categories|search|cart|checkout|orders|account|wishlist|notifications)$'),
  RegExp(r'^/(c|p|orders)/[^/]+$'),
  RegExp(r'^/account/(addresses|cards)$'),
];

bool isAppPath(String href) {
  final path = Uri.parse(href).path;
  return _appPaths.any((r) => r.hasMatch(path));
}

bool _isOwnHost(Uri uri) {
  if (_siteHost.isNotEmpty && uri.host == _siteHost) return true;
  final base = siteUrl.isNotEmpty ? siteUrl : AppConfig.apiBase;
  final baseUri = Uri.tryParse(base);
  return baseUri != null && uri.host == baseUri.host;
}

/// Follows a website link: an app screen, a website page or an outside link.
Future<void> openLink(BuildContext context, String href, {bool replace = false}) async {
  if (href.isEmpty) return;
  var path = href;
  if (path.startsWith('https://') || path.startsWith('http://')) {
    final uri = Uri.parse(path);
    if (_isOwnHost(uri)) {
      path = uri.path + (uri.query.isNotEmpty ? '?${uri.query}' : '');
    } else {
      await launchUrl(uri, mode: LaunchMode.externalApplication);
      return;
    }
  }
  if (isAppPath(path)) {
    if (replace) {
      context.go(path);
    } else {
      await context.push(path);
    }
    return;
  }
  final base = siteUrl.isNotEmpty ? siteUrl : AppConfig.apiBase;
  await launchUrl(Uri.parse('$base$path'), mode: LaunchMode.inAppBrowserView);
}
