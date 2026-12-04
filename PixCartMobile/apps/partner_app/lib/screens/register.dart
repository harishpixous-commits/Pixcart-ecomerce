import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

final _optionsProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/delivery/options'));
});

enum _Step { about, vehicle, documents, payouts, review }

const _stepMeta = <_Step, (String, IconData)>{
  _Step.about: ('About you', LucideIcons.userRound),
  _Step.vehicle: ('Vehicle', LucideIcons.bike),
  _Step.documents: ('Documents', LucideIcons.fileText),
  _Step.payouts: ('Payouts', LucideIcons.landmark),
  _Step.review: ('Submit', LucideIcons.badgeCheck),
};

class RegisterScreen extends ConsumerWidget {
  const RegisterScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final options = ref.watch(_optionsProvider);
    return options.when(
      data: (opts) => _RegisterBody(options: opts),
      loading: () => const Center(child: SpinningLoader()),
      error: (_, _) => const Center(child: Padding(
        padding: EdgeInsets.all(24),
        child: EmptyState(title: 'Could not load', body: 'Check your connection and try again.'),
      )),
    );
  }
}

class _RegisterBody extends ConsumerStatefulWidget {
  const _RegisterBody({required this.options});
  final Json options;

  @override
  ConsumerState<_RegisterBody> createState() => _RegisterBodyState();
}

class _RegisterBodyState extends ConsumerState<_RegisterBody> {
  _Step _step = _Step.about;
  bool _started = false;
  Json? _partner;

  final _nameCtrl = TextEditingController();
  final _cityCtrl = TextEditingController();
  final _addressCtrl = TextEditingController();
  final _vehicleNoCtrl = TextEditingController();
  final _licenseCtrl = TextEditingController();
  final _idNoCtrl = TextEditingController();
  final _holderCtrl = TextEditingController();
  final _accountCtrl = TextEditingController();
  final _confirmCtrl = TextEditingController();
  final _ifscCtrl = TextEditingController();
  final _upiCtrl = TextEditingController();

  String _vehicleType = 'bike';
  String _idType = 'aadhaar';
  String _payMode = 'bank';
  bool _agree = false;
  bool _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    final session = ref.read(sessionProvider);
    _nameCtrl.text = session.user?.name ?? '';
    final zones = widget.options.maps('zones');
    if (zones.isNotEmpty) _cityCtrl.text = zones.first.str('city');
  }

  @override
  void dispose() {
    _nameCtrl.dispose();
    _cityCtrl.dispose();
    _addressCtrl.dispose();
    _vehicleNoCtrl.dispose();
    _licenseCtrl.dispose();
    _idNoCtrl.dispose();
    _holderCtrl.dispose();
    _accountCtrl.dispose();
    _confirmCtrl.dispose();
    _ifscCtrl.dispose();
    _upiCtrl.dispose();
    super.dispose();
  }

  Future<void> _start() async {
    if (_nameCtrl.text.trim().length < 2) {
      setState(() => _error = 'Enter your full name');
      return;
    }
    setState(() { _busy = true; _error = null; });
    try {
      final p = asMap(await ref.read(apiProvider).post('/api/delivery/register', body: {
        'name': _nameCtrl.text.trim(),
        'city': _cityCtrl.text.trim(),
      }));
      setState(() { _partner = p; _started = true; _busy = false; });
    } catch (e) {
      setState(() { _error = e is ApiError ? e.message : 'Could not start registration'; _busy = false; });
    }
  }

  Future<void> _saveStep() async {
    setState(() { _busy = true; _error = null; });
    try {
      Json body;
      String path = '/api/delivery/me';
      switch (_step) {
        case _Step.about:
          body = {'name': _nameCtrl.text.trim(), 'city': _cityCtrl.text.trim(), 'address': _addressCtrl.text.trim()};
        case _Step.vehicle:
          body = {'vehicle_type': _vehicleType, 'vehicle_no': _vehicleType == 'cycle' ? '' : _vehicleNoCtrl.text.trim()};
        case _Step.documents:
          body = {
            if (_vehicleType != 'cycle') 'license_no': _licenseCtrl.text.trim(),
            'id_proof_type': _idType,
            if (_idNoCtrl.text.trim().isNotEmpty) 'id_proof_no': _idNoCtrl.text.trim(),
          };
        case _Step.payouts:
          path = '/api/delivery/me/bank';
          if (_payMode == 'bank') {
            body = {'holder': _holderCtrl.text.trim(), 'account_number': _accountCtrl.text.trim(), 'confirm_account_number': _confirmCtrl.text.trim(), 'ifsc': _ifscCtrl.text.trim()};
          } else {
            body = {'holder': _holderCtrl.text.trim(), 'upi': _upiCtrl.text.trim()};
          }
        case _Step.review:
          path = '/api/delivery/me/submit';
          body = {};
      }
      final p = asMap(await ref.read(apiProvider).request(_step == _Step.review ? 'POST' : 'PUT', path, body: body));
      setState(() {
        _partner = p;
        _busy = false;
        if (_step == _Step.review) {
          // submitted
        } else {
          final next = _Step.values.indexOf(_step) + 1;
          if (next < _Step.values.length) _step = _Step.values[next];
        }
      });
    } catch (e) {
      setState(() { _error = e is ApiError ? e.message : 'Could not save'; _busy = false; });
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    if (!widget.options.flag('registration_open', true) || !widget.options.flag('enabled', true)) {
      return Center(child: Padding(
        padding: const EdgeInsets.all(24),
        child: PcCard(child: Column(children: [
          Text('Registrations are closed', style: Tw.xl(color: t.ink)),
          const SizedBox(height: 4),
          Text('We are not adding new delivery partners right now. Please check again soon.', textAlign: TextAlign.center, style: Tw.body(color: t.inkSoft)),
        ])),
      ));
    }

    if (_partner != null && _partner!.str('kyc_status') == 'submitted') {
      return _UnderReview(partner: _partner!);
    }

    if (!_started && _partner == null) return _buildStart(t);
    return _buildWizard(t);
  }

  Widget _buildStart(PcTokens t) {
    return SingleChildScrollView(
      padding: const EdgeInsets.all(16),
      child: Center(child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 440),
        child: Container(
          decoration: BoxDecoration(
            color: Colors.white,
            borderRadius: BorderRadius.circular(t.radiusXl),
            boxShadow: shadowSm,
          ),
          clipBehavior: Clip.antiAlias,
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            Container(
              padding: const EdgeInsets.all(24),
              decoration: BoxDecoration(
                gradient: LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight, colors: [t.primary, t.primaryDark]),
              ),
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Container(
                  width: 48,
                  height: 48,
                  decoration: BoxDecoration(color: Colors.white.withValues(alpha: 0.15), borderRadius: BorderRadius.circular(16)),
                  alignment: Alignment.center,
                  child: const Icon(LucideIcons.bike, size: 28, color: Colors.white),
                ),
                const SizedBox(height: 12),
                Text('Become a delivery partner', style: Tw.x2l(color: Colors.white)),
                Text('5 short steps. You can stop and continue later.', style: Tw.sm(color: Colors.white.withValues(alpha: 0.8))),
              ]),
            ),
            Padding(
              padding: const EdgeInsets.all(24),
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                if (_error != null) ...[ErrorNote(_error), const SizedBox(height: 12)],
                TextField(
                  controller: _nameCtrl,
                  decoration: InputDecoration(
                    labelText: 'Your full name (as on your ID)',
                    border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)),
                  ),
                ),
                const SizedBox(height: 16),
                TextField(
                  controller: _cityCtrl,
                  decoration: InputDecoration(
                    labelText: 'City you want to deliver in',
                    border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)),
                  ),
                ),
                const SizedBox(height: 20),
                PcButton.text('Start registration', size: ButtonSize.lg, expand: true, icon: LucideIcons.arrowRight, loading: _busy, onPressed: _busy ? null : _start),
              ]),
            ),
          ]),
        ),
      )),
    );
  }

  Widget _buildWizard(PcTokens t) {
    final stepIdx = _Step.values.indexOf(_step);
    return SingleChildScrollView(
      padding: const EdgeInsets.all(16),
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Text('Delivery partner registration', style: Tw.sm(weight: Tw.semibold, color: t.primary)),
        Text("Hi ${_nameCtrl.text.trim().split(' ').first}, let's get you on the road", style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 16),
        Row(children: [
          for (var i = 0; i < _Step.values.length; i++) ...[
            if (i > 0) const SizedBox(width: 6),
            Expanded(child: Column(children: [
              Container(
                height: 6,
                decoration: BoxDecoration(
                  color: i < stepIdx ? t.success : i == stepIdx ? t.primary : t.line,
                  borderRadius: BorderRadius.circular(3),
                ),
              ),
              const SizedBox(height: 6),
              Container(
                width: 36,
                height: 36,
                decoration: BoxDecoration(
                  color: i == stepIdx ? t.primary : i < stepIdx ? t.successLight : Colors.white,
                  shape: BoxShape.circle,
                  border: i > stepIdx ? Border.all(color: t.line) : null,
                  boxShadow: i == stepIdx ? shadowMd : null,
                ),
                alignment: Alignment.center,
                child: Icon(
                  i < stepIdx ? LucideIcons.check : _stepMeta[_Step.values[i]]!.$2,
                  size: 16,
                  color: i == stepIdx ? Colors.white : i < stepIdx ? t.success : t.inkFaint,
                ),
              ),
            ])),
          ],
        ]),
        const SizedBox(height: 20),
        PcCard(
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            if (_error != null) ...[ErrorNote(_error), const SizedBox(height: 12)],
            _buildStepContent(t),
          ]),
        ),
        if (stepIdx > 0 && _step != _Step.review) ...[
          const SizedBox(height: 12),
          GestureDetector(
            onTap: () => setState(() => _step = _Step.values[stepIdx - 1]),
            child: Row(mainAxisSize: MainAxisSize.min, children: [
              Icon(LucideIcons.arrowLeft, size: 16, color: t.inkSoft),
              const SizedBox(width: 4),
              Text('Back to ${_stepMeta[_Step.values[stepIdx - 1]]!.$1.toLowerCase()}', style: Tw.sm(weight: Tw.semibold, color: t.inkSoft)),
            ]),
          ),
        ],
      ]),
    );
  }

  Widget _buildStepContent(PcTokens t) {
    switch (_step) {
      case _Step.about:
        return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Text('About you', style: Tw.xl(color: t.ink)),
          Text('Your photo and name are shown to customers when you deliver.', style: Tw.body(color: t.inkSoft)),
          const SizedBox(height: 16),
          TextField(controller: _nameCtrl, decoration: InputDecoration(labelText: 'Full name (as on your ID)', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          const SizedBox(height: 12),
          TextField(controller: _cityCtrl, decoration: InputDecoration(labelText: 'City', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          const SizedBox(height: 12),
          TextField(controller: _addressCtrl, decoration: InputDecoration(labelText: 'Home address', hintText: 'House number, street, area, PIN code', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg))), maxLines: 3),
          const SizedBox(height: 16),
          PcButton.text('Save and continue', size: ButtonSize.lg, icon: LucideIcons.arrowRight, loading: _busy, onPressed: _busy ? null : _saveStep),
        ]);
      case _Step.vehicle:
        final vehicles = widget.options.obj('vehicles');
        return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Text('Your vehicle', style: Tw.xl(color: t.ink)),
          Text('Requests are matched to what you ride.', style: Tw.body(color: t.inkSoft)),
          const SizedBox(height: 16),
          Wrap(spacing: 8, runSpacing: 8, children: [
            for (final type in vehicles.entries)
              _VehicleChip(label: '$type.value', type: type.key, selected: _vehicleType == type.key, onTap: () => setState(() => _vehicleType = type.key)),
          ]),
          if (_vehicleType != 'cycle') ...[
            const SizedBox(height: 16),
            TextField(controller: _vehicleNoCtrl, decoration: InputDecoration(labelText: 'Vehicle number', hintText: 'TN 38 AB 1234', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          ],
          const SizedBox(height: 16),
          PcButton.text('Save and continue', size: ButtonSize.lg, icon: LucideIcons.arrowRight, loading: _busy, onPressed: _busy ? null : _saveStep),
        ]);
      case _Step.documents:
        return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Text('Documents', style: Tw.xl(color: t.ink)),
          Text('Only the verification team sees these.', style: Tw.body(color: t.inkSoft)),
          const SizedBox(height: 16),
          if (_vehicleType == 'cycle')
            Container(
              padding: const EdgeInsets.all(12),
              decoration: BoxDecoration(color: t.page, borderRadius: BorderRadius.circular(t.radiusLg)),
              child: Text('You ride a bicycle, so no driving licence is needed.', style: Tw.sm(color: t.inkSoft)),
            )
          else ...[
            Text('Driving licence', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
            const SizedBox(height: 8),
            TextField(controller: _licenseCtrl, decoration: InputDecoration(labelText: 'Licence number', hintText: 'TN38 20190012345', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          ],
          const SizedBox(height: 16),
          Text('ID proof', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
          const SizedBox(height: 8),
          Wrap(spacing: 8, children: [
            for (final type in ['aadhaar', 'pan', 'voter_id', 'passport'])
              ChoiceChip(
                label: Text(type == 'aadhaar' ? 'Aadhaar' : type == 'pan' ? 'PAN' : type == 'voter_id' ? 'Voter ID' : 'Passport'),
                selected: _idType == type,
                onSelected: (_) => setState(() => _idType = type),
                selectedColor: t.primary,
                labelStyle: TextStyle(color: _idType == type ? Colors.white : t.ink),
              ),
          ]),
          const SizedBox(height: 8),
          TextField(controller: _idNoCtrl, decoration: InputDecoration(labelText: '${_idType == 'aadhaar' ? 'Aadhaar' : _idType.toUpperCase()} number', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          const SizedBox(height: 16),
          PcButton.text('Save and continue', size: ButtonSize.lg, icon: LucideIcons.arrowRight, loading: _busy, onPressed: _busy ? null : _saveStep),
        ]);
      case _Step.payouts:
        return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Text('Where should we pay you?', style: Tw.xl(color: t.ink)),
          Text('Your earnings are paid every week.', style: Tw.body(color: t.inkSoft)),
          const SizedBox(height: 16),
          Container(
            decoration: BoxDecoration(color: t.page, borderRadius: BorderRadius.circular(t.radiusLg)),
            padding: const EdgeInsets.all(4),
            child: Row(children: [
              Expanded(child: GestureDetector(
                onTap: () => setState(() => _payMode = 'bank'),
                child: Container(
                  padding: const EdgeInsets.symmetric(vertical: 10),
                  decoration: BoxDecoration(
                    color: _payMode == 'bank' ? Colors.white : Colors.transparent,
                    borderRadius: BorderRadius.circular(t.radiusLg - 2),
                    boxShadow: _payMode == 'bank' ? shadowSm : null,
                  ),
                  alignment: Alignment.center,
                  child: Text('Bank account', style: Tw.sm(weight: Tw.semibold, color: _payMode == 'bank' ? t.ink : t.inkSoft)),
                ),
              )),
              Expanded(child: GestureDetector(
                onTap: () => setState(() => _payMode = 'upi'),
                child: Container(
                  padding: const EdgeInsets.symmetric(vertical: 10),
                  decoration: BoxDecoration(
                    color: _payMode == 'upi' ? Colors.white : Colors.transparent,
                    borderRadius: BorderRadius.circular(t.radiusLg - 2),
                    boxShadow: _payMode == 'upi' ? shadowSm : null,
                  ),
                  alignment: Alignment.center,
                  child: Text('UPI ID', style: Tw.sm(weight: Tw.semibold, color: _payMode == 'upi' ? t.ink : t.inkSoft)),
                ),
              )),
            ]),
          ),
          const SizedBox(height: 16),
          TextField(controller: _holderCtrl, decoration: InputDecoration(labelText: 'Account holder name', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          const SizedBox(height: 12),
          if (_payMode == 'bank') ...[
            TextField(controller: _accountCtrl, decoration: InputDecoration(labelText: 'Account number', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg))), keyboardType: TextInputType.number),
            const SizedBox(height: 12),
            TextField(controller: _confirmCtrl, decoration: InputDecoration(labelText: 'Re-enter account number', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg))), keyboardType: TextInputType.number),
            const SizedBox(height: 12),
            TextField(controller: _ifscCtrl, decoration: InputDecoration(labelText: 'IFSC', hintText: 'SBIN0001234', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          ] else
            TextField(controller: _upiCtrl, decoration: InputDecoration(labelText: 'UPI ID', hintText: 'name@okaxis', border: OutlineInputBorder(borderRadius: BorderRadius.circular(t.radiusLg)))),
          const SizedBox(height: 16),
          PcButton.text('Save and continue', size: ButtonSize.lg, icon: LucideIcons.arrowRight, loading: _busy, onPressed: _busy ? null : _saveStep),
        ]);
      case _Step.review:
        return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Text('Check and submit', style: Tw.xl(color: t.ink)),
          Text('Make sure everything is right. The team reviews your registration, usually within a day.', style: Tw.body(color: t.inkSoft)),
          const SizedBox(height: 16),
          Row(children: [
            SizedBox(
              width: 24,
              height: 24,
              child: Checkbox(
                value: _agree,
                onChanged: (v) => setState(() => _agree = v ?? false),
                activeColor: t.primary,
              ),
            ),
            const SizedBox(width: 8),
            Expanded(child: Text('I confirm these details and documents are mine and correct.', style: Tw.sm(color: t.ink))),
          ]),
          const SizedBox(height: 16),
          PcButton.text('Submit for review', size: ButtonSize.lg, expand: true, loading: _busy, onPressed: _agree && !_busy ? _saveStep : null),
        ]);
    }
  }
}

class _VehicleChip extends StatelessWidget {
  const _VehicleChip({required this.label, required this.type, required this.selected, required this.onTap});
  final String label;
  final String type;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final icon = switch (type) {
      'bike' || 'scooter' || 'cycle' => LucideIcons.bike,
      'ev' => LucideIcons.zap,
      'auto' => LucideIcons.car,
      'van' => LucideIcons.truck,
      _ => LucideIcons.bike,
    };
    return GestureDetector(
      onTap: onTap,
      child: Container(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
        decoration: BoxDecoration(
          color: selected ? t.primaryLight.withValues(alpha: 0.5) : Colors.white,
          borderRadius: BorderRadius.circular(16),
          border: Border.all(color: selected ? t.primary : t.line, width: selected ? 2 : 1),
          boxShadow: selected ? shadowSm : null,
        ),
        child: Column(children: [
          Icon(icon, size: 28, color: selected ? t.primary : t.inkSoft),
          const SizedBox(height: 4),
          Text(type, style: Tw.sm(weight: Tw.semibold, color: selected ? t.primary : t.ink)),
        ]),
      ),
    );
  }
}

class _UnderReview extends StatelessWidget {
  const _UnderReview({required this.partner});
  final Json partner;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final name = partner.str('name').trim().split(' ').first;
    return SingleChildScrollView(
      padding: const EdgeInsets.all(16),
      child: Center(child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 480),
        child: Column(children: [
          PcCard(
            child: Column(children: [
              Container(
                width: 64,
                height: 64,
                decoration: BoxDecoration(color: t.accentLight, borderRadius: BorderRadius.circular(32)),
                alignment: Alignment.center,
                child: const Icon(LucideIcons.hourglass, size: 32, color: Color(0xFF8A5A00)),
              ),
              const SizedBox(height: 16),
              Text('Thanks, $name! You are under review', textAlign: TextAlign.center, style: Tw.x2l(color: t.ink)),
              const SizedBox(height: 4),
              Text('We are checking your documents. We will send a message as soon as you are approved.', textAlign: TextAlign.center, style: Tw.body(color: t.inkSoft)),
              const SizedBox(height: 24),
              const _TimelineStep(label: 'Registered', done: true),
              const _TimelineStep(label: 'Documents sent', done: true),
              const _TimelineStep(label: 'Verification by our team', done: false, active: true),
              const _TimelineStep(label: 'Start delivering', done: false, last: true),
            ]),
          ),
          const SizedBox(height: 16),
          PcCard(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('Meanwhile, install the partner app', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
              const SizedBox(height: 4),
              Text('So delivery requests reach you instantly once you are approved.', style: Tw.sm(color: t.inkSoft)),
            ]),
          ),
          const SizedBox(height: 16),
          GestureDetector(
            onTap: () => context.go('/help'),
            child: Text('Questions? Contact the delivery team', style: Tw.sm(color: t.inkSoft)),
          ),
        ]),
      )),
    );
  }
}

class _TimelineStep extends StatelessWidget {
  const _TimelineStep({required this.label, required this.done, this.active = false, this.last = false});
  final String label;
  final bool done;
  final bool active;
  final bool last;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Column(children: [
        Container(
          width: 28,
          height: 28,
          decoration: BoxDecoration(
            color: done ? t.success : active ? t.accent : t.page,
            shape: BoxShape.circle,
          ),
          alignment: Alignment.center,
          child: done
              ? const Icon(LucideIcons.check, size: 14, color: Colors.white)
              : active
                  ? Icon(LucideIcons.hourglass, size: 14, color: t.ink)
                  : Icon(LucideIcons.partyPopper, size: 14, color: t.inkFaint),
        ),
        if (!last) Container(width: 2, height: 32, color: done ? t.success : t.line),
      ]),
      const SizedBox(width: 12),
      Padding(
        padding: const EdgeInsets.only(top: 4),
        child: Text(label, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
      ),
    ]);
  }
}
