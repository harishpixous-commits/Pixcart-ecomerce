import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shop/bill.dart';
import '../shop/frame.dart';

final _checkoutProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/checkout'));
});

class CheckoutScreen extends ConsumerStatefulWidget {
  const CheckoutScreen({super.key});

  @override
  ConsumerState<CheckoutScreen> createState() => _CheckoutScreenState();
}

class _CheckoutScreenState extends ConsumerState<CheckoutScreen> {
  String? _selectedAddressId;
  String _paymentMethod = 'online';
  bool _placing = false;
  String? _error;

  @override
  Widget build(BuildContext context) {
    final data = ref.watch(_checkoutProvider);
    return data.when(
      loading: () => const ShopBody(children: [ListSkeleton(title: true)]),
      error: (e, _) => ShopBody(children: [
        ErrorNote(ApiError.messageOf(e, 'Could not load checkout')),
        const SizedBox(height: 16),
        PcButton.text('Go to cart', onPressed: () => context.go('/cart')),
      ]),
      data: (d) => _CheckoutView(
        data: d,
        selectedAddressId: _selectedAddressId,
        paymentMethod: _paymentMethod,
        placing: _placing,
        error: _error,
        onSelectAddress: (id) => setState(() => _selectedAddressId = id),
        onSelectPayment: (m) => setState(() => _paymentMethod = m),
        onPlace: () => _placeOrder(d),
      ),
    );
  }

  Future<void> _placeOrder(Json data) async {
    final addresses = data.maps('addresses');
    final addrId = _selectedAddressId ?? (addresses.isNotEmpty ? addresses.first.str('id') : '');
    if (addrId.isEmpty) {
      setState(() => _error = 'Please select a delivery address.');
      return;
    }
    setState(() { _placing = true; _error = null; });
    try {
      final result = asMap(await ref.read(apiProvider).post('/api/checkout', body: {
        'address_id': addrId,
        'payment_method': _paymentMethod,
      }));
      await ref.read(sessionProvider.notifier).refreshCart();
      if (!mounted) return;
      final orderId = result.str('order_id');
      if (_paymentMethod == 'cod' || result.str('status') == 'placed') {
        context.go('/orders/$orderId');
      } else {
        _showPaymentPending(orderId, result);
      }
    } catch (e) {
      if (mounted) setState(() { _error = ApiError.messageOf(e, 'Could not place order'); _placing = false; });
    }
  }

  void _showPaymentPending(String orderId, Json result) {
    showPcSheet<void>(context, title: 'Complete payment', builder: (ctx) {
      final t = ctx.pc;
      final amount = result.integer('amount');
      return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Container(
          padding: const EdgeInsets.all(20),
          decoration: BoxDecoration(color: t.accentLight, borderRadius: BorderRadius.circular(t.radiusXl)),
          child: Column(children: [
            Icon(LucideIcons.clock, size: 32, color: t.accent),
            const SizedBox(height: 12),
            Text('Payment pending', style: Tw.lg(weight: Tw.bold, color: t.ink)),
            const SizedBox(height: 4),
            Text(
              amount > 0 ? 'Pay ${rupees(amount)} to confirm your order.' : 'Complete the payment to confirm your order.',
              textAlign: TextAlign.center,
              style: Tw.sm(color: t.inkSoft),
            ),
          ]),
        ),
        const SizedBox(height: 16),
        Text(
          'In a live store the payment gateway opens here. This demo skips actual payments.',
          style: Tw.xs(color: t.inkFaint),
          textAlign: TextAlign.center,
        ),
        const SizedBox(height: 16),
        PcButton.text('View order', size: ButtonSize.lg, expand: true, onPressed: () {
          Navigator.of(ctx).pop();
          context.go('/orders/$orderId');
        }),
      ]);
    });
  }
}

class _CheckoutView extends StatelessWidget {
  const _CheckoutView({
    required this.data,
    required this.selectedAddressId,
    required this.paymentMethod,
    required this.placing,
    required this.error,
    required this.onSelectAddress,
    required this.onSelectPayment,
    required this.onPlace,
  });
  final Json data;
  final String? selectedAddressId;
  final String paymentMethod;
  final bool placing;
  final String? error;
  final ValueChanged<String> onSelectAddress;
  final ValueChanged<String> onSelectPayment;
  final VoidCallback onPlace;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final addresses = data.maps('addresses');
    final cart = CartView(data.obj('cart'));
    final s = cart.summary;
    final activeId = selectedAddressId ?? (addresses.isNotEmpty ? addresses.first.str('id') : '');

    return ShopBody(
      gap: 12,
      children: [
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 4),
          child: Text('Checkout', style: Tw.heading(24, color: t.ink)),
        ),

        _Section(
          icon: LucideIcons.mapPin,
          title: 'Delivery address',
          child: addresses.isEmpty
              ? Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                  Text('No addresses saved. Add one to continue.', style: Tw.sm(color: t.inkSoft)),
                  const SizedBox(height: 8),
                  PcButton.text('Add address', variant: ButtonVariant.secondary, size: ButtonSize.sm, onPressed: () {}),
                ])
              : Column(children: [
                  for (final a in addresses) ...[
                    _AddressOption(
                      address: Address(a),
                      selected: a.str('id') == activeId,
                      onTap: () => onSelectAddress(a.str('id')),
                    ),
                    const SizedBox(height: 8),
                  ],
                ]),
        ),

        _Section(
          icon: LucideIcons.shoppingBag,
          title: 'Order summary (${s.itemCount} item${s.itemCount == 1 ? '' : 's'})',
          child: Column(children: [
            for (final g in cart.groups)
              for (final line in g.lines) ...[
                _ItemRow(line: line),
                const SizedBox(height: 8),
              ],
          ]),
        ),

        _Section(
          icon: LucideIcons.indianRupee,
          title: 'Bill details',
          child: BillDetails(
            bill: BillData.fromSummary(s),
            deliveryLabel: cart.checkout?.str('delivery_label', 'Delivery fee') ?? 'Delivery fee',
            deliveryInfo: cart.checkout?.str('delivery_info') ?? '',
            hints: cart.hints,
            totalLabel: 'Total',
          ),
        ),

        _Section(
          icon: LucideIcons.creditCard,
          title: 'Payment method',
          child: Column(children: [
            if (cart.onlineAvailable)
              _PaymentOption(
                icon: LucideIcons.creditCard,
                label: 'Pay online',
                subtitle: 'UPI, card, net banking, wallet',
                selected: paymentMethod == 'online',
                onTap: () => onSelectPayment('online'),
              ),
            if (cart.codAvailable) ...[
              const SizedBox(height: 8),
              _PaymentOption(
                icon: LucideIcons.banknote,
                label: 'Cash on delivery',
                subtitle: s.codFee > 0 ? '+${rupees(s.codFee)} COD fee' : 'Pay when you receive',
                selected: paymentMethod == 'cod',
                onTap: () => onSelectPayment('cod'),
              ),
            ],
          ]),
        ),

        if (error != null)
          Container(
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
            decoration: BoxDecoration(color: t.buyLight, borderRadius: BorderRadius.circular(t.radiusLg)),
            child: Text(error!, style: Tw.sm(color: t.buy)),
          ),

        PcButton.text(
          placing ? 'Placing order…' : 'Place order · ${rupees(s.grandTotal)}',
          variant: ButtonVariant.buy,
          size: ButtonSize.lg,
          expand: true,
          loading: placing,
          onPressed: placing ? null : onPlace,
        ),

        Padding(
          padding: const EdgeInsets.symmetric(vertical: 8),
          child: Text(
            'By placing your order you agree to the terms and conditions and privacy policy.',
            textAlign: TextAlign.center,
            style: Tw.xs(color: t.inkFaint),
          ),
        ),
      ],
    );
  }
}

class _Section extends StatelessWidget {
  const _Section({required this.icon, required this.title, required this.child});
  final IconData icon;
  final String title;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(
        color: Colors.white,
        borderRadius: BorderRadius.circular(t.radius2xl),
        border: Border.all(color: Colors.black.withValues(alpha: 0.05)),
        boxShadow: shadowSm,
      ),
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Row(children: [
          Icon(icon, size: 18, color: t.primary),
          const SizedBox(width: 8),
          Text(title, style: Tw.sm(weight: Tw.bold, color: t.ink)),
        ]),
        const SizedBox(height: 12),
        child,
      ]),
    );
  }
}

class _AddressOption extends StatelessWidget {
  const _AddressOption({required this.address, required this.selected, required this.onTap});
  final Address address;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return GestureDetector(
      onTap: onTap,
      child: Container(
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(
          borderRadius: BorderRadius.circular(t.radiusLg),
          border: Border.all(color: selected ? t.primary : t.line, width: selected ? 2 : 1),
          color: selected ? t.primaryLight.withValues(alpha: 0.3) : null,
        ),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Container(
            margin: const EdgeInsets.only(top: 2),
            width: 20,
            height: 20,
            decoration: BoxDecoration(
              shape: BoxShape.circle,
              border: Border.all(color: selected ? t.primary : t.inkFaint, width: 2),
              color: selected ? t.primary : Colors.transparent,
            ),
            child: selected ? const Icon(LucideIcons.check, size: 12, color: Colors.white) : null,
          ),
          const SizedBox(width: 10),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Text(address.fullName, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
              if (address.kind.isNotEmpty) ...[
                const SizedBox(width: 6),
                Container(
                  padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 1),
                  decoration: BoxDecoration(color: t.page, borderRadius: BorderRadius.circular(4)),
                  child: Text(address.kind.toUpperCase(), style: Tw.px(10, line: 14, weight: Tw.semibold, color: t.inkFaint)),
                ),
              ],
            ]),
            Text(address.oneLine, style: Tw.sm(color: t.inkSoft)),
            if (address.phone.isNotEmpty) Text(address.phone, style: Tw.xs(color: t.inkFaint)),
          ])),
        ]),
      ),
    );
  }
}

class _PaymentOption extends StatelessWidget {
  const _PaymentOption({required this.icon, required this.label, required this.subtitle, required this.selected, required this.onTap});
  final IconData icon;
  final String label;
  final String subtitle;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return GestureDetector(
      onTap: onTap,
      child: Container(
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(
          borderRadius: BorderRadius.circular(t.radiusLg),
          border: Border.all(color: selected ? t.primary : t.line, width: selected ? 2 : 1),
          color: selected ? t.primaryLight.withValues(alpha: 0.3) : null,
        ),
        child: Row(children: [
          Container(
            width: 20,
            height: 20,
            decoration: BoxDecoration(
              shape: BoxShape.circle,
              border: Border.all(color: selected ? t.primary : t.inkFaint, width: 2),
              color: selected ? t.primary : Colors.transparent,
            ),
            child: selected ? const Icon(LucideIcons.check, size: 12, color: Colors.white) : null,
          ),
          const SizedBox(width: 10),
          Icon(icon, size: 20, color: selected ? t.primary : t.inkSoft),
          const SizedBox(width: 8),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(label, style: Tw.sm(weight: Tw.semibold, color: t.ink)),
            Text(subtitle, style: Tw.xs(color: t.inkSoft)),
          ])),
        ]),
      ),
    );
  }
}

class _ItemRow extends StatelessWidget {
  const _ItemRow({required this.line});
  final CartLine line;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    return Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
      ClipRRect(
        borderRadius: BorderRadius.circular(t.radiusLg),
        child: ProductImage(src: line.image, alt: line.title, width: 56, height: 56),
      ),
      const SizedBox(width: 10),
      Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(line.title, maxLines: 2, overflow: TextOverflow.ellipsis, style: Tw.sm(color: t.ink)),
        if (line.variantLabel.isNotEmpty) Text(line.variantLabel, style: Tw.xs(color: t.inkFaint)),
        Row(children: [
          Text('Qty: ${line.qty}', style: Tw.xs(color: t.inkSoft)),
          const SizedBox(width: 8),
          Price(price: line.price, mrp: line.mrp, size: 'sm'),
        ]),
      ])),
    ]);
  }
}
