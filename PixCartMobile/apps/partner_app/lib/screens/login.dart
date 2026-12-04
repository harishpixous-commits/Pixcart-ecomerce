import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

class PartnerLoginScreen extends ConsumerStatefulWidget {
  const PartnerLoginScreen({super.key});

  @override
  ConsumerState<PartnerLoginScreen> createState() => _PartnerLoginScreenState();
}

class _PartnerLoginScreenState extends ConsumerState<PartnerLoginScreen> {
  final _phone = TextEditingController();
  final _otp = TextEditingController();
  String? _error;
  String? _requestId;
  bool _busy = false;

  @override
  void dispose() {
    _phone.dispose();
    _otp.dispose();
    super.dispose();
  }

  Future<void> _sendOtp() async {
    final phone = _phone.text.replaceAll(RegExp(r'\D'), '');
    if (phone.length < 10) {
      setState(() => _error = 'Enter your 10-digit phone number');
      return;
    }
    setState(() { _busy = true; _error = null; });
    try {
      final r = asMap(await ref.read(apiProvider).post('/api/auth/otp', body: {'phone': phone}));
      setState(() { _requestId = r['request_id'] as String? ?? ''; _busy = false; });
    } catch (e) {
      setState(() { _error = e is ApiError ? e.message : 'Could not send OTP'; _busy = false; });
    }
  }

  Future<void> _verifyOtp() async {
    final otp = _otp.text.trim();
    if (otp.length < 4) {
      setState(() => _error = 'Enter the OTP');
      return;
    }
    setState(() { _busy = true; _error = null; });
    try {
      final r = asMap(await ref.read(apiProvider).post('/api/auth/otp/verify', body: {
        'phone': _phone.text.replaceAll(RegExp(r'\D'), ''),
        'otp': otp,
        if (_requestId != null && _requestId!.isNotEmpty) 'request_id': _requestId,
      }));
      final token = r['access_token'] as String?;
      final user = User(asMap(r['user']));
      if (token != null) {
        await ref.read(sessionProvider.notifier).signIn(token, user);
        if (mounted) {
          final next = GoRouterState.of(context).uri.queryParameters['next'];
          context.go(next != null ? Uri.decodeComponent(next) : '/');
        }
      }
    } catch (e) {
      setState(() { _error = e is ApiError ? e.message : 'Could not verify'; _busy = false; });
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return SingleChildScrollView(
      padding: const EdgeInsets.all(24),
      child: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 400),
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            const SizedBox(height: 32),
            Container(
              width: 56,
              height: 56,
              decoration: BoxDecoration(color: t.primaryLight, borderRadius: BorderRadius.circular(16)),
              alignment: Alignment.center,
              child: Icon(LucideIcons.bike, size: 28, color: t.primary),
            ),
            const SizedBox(height: 20),
            Text('Delivery partner sign in', style: Tw.x2l(color: t.ink)),
            const SizedBox(height: 4),
            Text('Sign in with your registered phone number.', style: Tw.body(color: t.inkSoft)),
            const SizedBox(height: 24),
            if (_error != null) ...[ErrorNote(_error), const SizedBox(height: 12)],
            if (_requestId == null) ...[
              TextField(
                controller: _phone,
                decoration: InputDecoration(
                  labelText: 'Phone number',
                  hintText: '10-digit mobile number',
                  prefixText: '+91 ',
                  border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)),
                ),
                keyboardType: TextInputType.phone,
                maxLength: 10,
              ),
              const SizedBox(height: 16),
              PcButton.text('Send OTP', size: ButtonSize.lg, expand: true, loading: _busy, onPressed: _busy ? null : _sendOtp),
            ] else ...[
              Text('OTP sent to +91 ${_phone.text}', style: Tw.sm(color: t.inkSoft)),
              const SizedBox(height: 12),
              TextField(
                controller: _otp,
                decoration: InputDecoration(
                  labelText: 'Enter OTP',
                  border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)),
                ),
                keyboardType: TextInputType.number,
                maxLength: 6,
                autofocus: true,
              ),
              const SizedBox(height: 16),
              PcButton.text('Verify and sign in', size: ButtonSize.lg, expand: true, loading: _busy, onPressed: _busy ? null : _verifyOtp),
              const SizedBox(height: 12),
              Center(child: GestureDetector(
                onTap: () => setState(() { _requestId = null; _otp.clear(); _error = null; }),
                child: Text('Use a different number', style: Tw.sm(weight: Tw.semibold, color: t.primary)),
              )),
            ],
            const SizedBox(height: 32),
            Center(child: GestureDetector(
              onTap: () => context.go('/register'),
              child: RichText(text: TextSpan(children: [
                TextSpan(text: 'New partner? ', style: Tw.sm(color: t.inkSoft)),
                TextSpan(text: 'Register here', style: Tw.sm(weight: Tw.semibold, color: t.primary)),
              ])),
            )),
          ]),
        ),
      ),
    );
  }
}
