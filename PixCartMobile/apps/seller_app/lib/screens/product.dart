import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

class SellerProductScreen extends ConsumerStatefulWidget {
  const SellerProductScreen({super.key, required this.id});
  final String id;

  @override
  ConsumerState<SellerProductScreen> createState() => _SellerProductScreenState();
}

class _SellerProductScreenState extends ConsumerState<SellerProductScreen> {
  Json? _product;
  bool _loading = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() { _loading = true; _error = null; });
    try {
      final data = asMap(await ref.read(apiProvider).getMap('/api/seller/products/${widget.id}'));
      setState(() { _product = data; _loading = false; });
    } catch (e) {
      setState(() { _error = e is ApiError ? e.message : 'Could not load product'; _loading = false; });
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    if (_loading) return const Center(child: SpinningLoader());
    if (_error != null) {
      return SellerBody(children: [
        EmptyState(title: 'Product not found', body: _error, action: PcButton.text('Go back', onPressed: () => context.pop())),
      ]);
    }
    final p = _product!;
    final images = p.strings('images');
    final variants = p.maps('variants');

    return SellerBody(
      onRefresh: () async => _load(),
      children: [
        Row(children: [
          GestureDetector(onTap: () => context.pop(), child: Icon(LucideIcons.arrowLeft, size: 20, color: t.ink)),
          const SizedBox(width: 12),
          Expanded(child: Text(p.str('title'), maxLines: 2, overflow: TextOverflow.ellipsis, style: Tw.xl(color: t.ink))),
        ]),
        if (images.isNotEmpty)
          Container(
            height: 200,
            decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(t.radiusLg)),
            clipBehavior: Clip.antiAlias,
            child: ProductImage(src: images.first, fit: BoxFit.contain, width: double.infinity, height: 200),
          ),
        PcCard(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Text(rupees(p.integer('price')), style: Tw.x2l(color: t.ink)),
              if (p.integer('mrp') > p.integer('price')) ...[
                const SizedBox(width: 10),
                Text(rupees(p.integer('mrp')), style: Tw.base(color: t.inkFaint).copyWith(decoration: TextDecoration.lineThrough)),
                const SizedBox(width: 6),
                Text('${p.integer('discount_pct')}% off', style: Tw.sm(weight: Tw.semibold, color: t.success)),
              ],
            ]),
            const SizedBox(height: 8),
            Row(children: [
              StatusPill(status: p.str('status')),
              const SizedBox(width: 6),
              if (p.flag('in_stock', true))
                Pill('${p.integer('stock')} in stock', tone: PillTone.green)
              else
                const Pill('Out of stock', tone: PillTone.red),
            ]),
            if (p.str('brand').isNotEmpty) ...[
              const SizedBox(height: 8),
              Text('Brand: ${p.str('brand')}', style: Tw.sm(color: t.inkSoft)),
            ],
          ]),
        ),
        if (p.str('description').isNotEmpty) PcCard(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Description', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
            const SizedBox(height: 4),
            Text(p.str('description'), style: Tw.sm(color: t.inkSoft)),
          ]),
        ),
        if (variants.isNotEmpty) PcCard(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Variants (${variants.length})', style: Tw.sm(weight: Tw.semibold, color: t.ink)),
            const SizedBox(height: 8),
            for (final v in variants) ...[
              Row(children: [
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text(v.str('label').isNotEmpty ? v.str('label') : 'Default', style: Tw.sm(color: t.ink)),
                  Text('Stock: ${v.integer('stock')}', style: Tw.xs(color: t.inkSoft)),
                ])),
                Text(rupees(v.integer('price')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
              ]),
              if (v != variants.last) const Divider(height: 12),
            ],
          ]),
        ),
        if (p.dbl('rating_avg') > 0) PcCard(
          child: Row(children: [
            TileRating(avg: p.dbl('rating_avg'), count: p.integer('rating_count')),
            const Spacer(),
            Text('${p.integer('rating_count')} reviews', style: Tw.sm(color: t.inkSoft)),
          ]),
        ),
      ],
    );
  }
}
