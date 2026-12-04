import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixcart_core/pixcart_core.dart';
import 'package:pixcart_ui/pixcart_ui.dart';

import '../shell/frame.dart';

final _productsProvider = FutureProvider.autoDispose<Json>((ref) async {
  return asMap(await ref.read(apiProvider).getMap('/api/seller/products', query: {'page_size': 20}));
});

class SellerProductsScreen extends ConsumerWidget {
  const SellerProductsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final t = context.pc;
    final data = ref.watch(_productsProvider);
    return SellerBody(
      onRefresh: () async => ref.invalidate(_productsProvider),
      children: [
        Text('Products', style: Tw.x2l(color: t.ink)),
        const SizedBox(height: 4),
        data.when(
          data: (d) {
            final items = d.maps('items');
            if (items.isEmpty) {
              return const Padding(
                padding: EdgeInsets.symmetric(vertical: 40),
                child: EmptyState(title: 'No products', body: 'Your listings will appear here.'),
              );
            }
            return Column(children: [
              for (final p in items) ...[
                _ProductRow(product: p),
                const SizedBox(height: 8),
              ],
              if (d.integer('total') > items.length)
                Text('${d.integer('total') - items.length} more products', textAlign: TextAlign.center, style: Tw.sm(color: t.inkSoft)),
            ]);
          },
          loading: () => const Column(children: [
            DelayedFallback(child: SkeletonBlock(height: 80)),
            SizedBox(height: 8),
            DelayedFallback(child: SkeletonBlock(height: 80)),
          ]),
          error: (_, _) => Text('Could not load products.', style: Tw.body(color: t.inkSoft)),
        ),
      ],
    );
  }
}

class _ProductRow extends StatelessWidget {
  const _ProductRow({required this.product});
  final Json product;

  @override
  Widget build(BuildContext context) {
    final t = context.pc;
    final inStock = product.flag('in_stock', true);
    final lowStock = product.flag('low_stock');
    return GestureDetector(
      onTap: () => context.push('/products/${product.str('id')}'),
      child: PcCard(
        child: Row(children: [
          Container(
            width: 56,
            height: 56,
            decoration: BoxDecoration(color: t.page, borderRadius: BorderRadius.circular(8)),
            clipBehavior: Clip.antiAlias,
            child: product.str('image').isNotEmpty
                ? ProductImage(src: product.str('image'), width: 56, height: 56)
                : Icon(LucideIcons.package, size: 24, color: t.inkFaint),
          ),
          const SizedBox(width: 12),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(product.str('title'), maxLines: 2, overflow: TextOverflow.ellipsis, style: Tw.sm(weight: Tw.medium, color: t.ink)),
            const SizedBox(height: 2),
            Row(children: [
              Text(rupees(product.integer('price')), style: Tw.sm(weight: Tw.bold, color: t.ink)),
              if (product.integer('mrp') > product.integer('price')) ...[
                const SizedBox(width: 6),
                Text(rupees(product.integer('mrp')), style: Tw.xs(color: t.inkFaint).copyWith(decoration: TextDecoration.lineThrough)),
              ],
            ]),
            Row(children: [
              if (!inStock) const Pill('Out of stock', tone: PillTone.red)
              else if (lowStock) const Pill('Low stock', tone: PillTone.amber)
              else Pill('${product.integer('stock')} in stock', tone: PillTone.green),
              const SizedBox(width: 6),
              StatusPill(status: product.str('status')),
            ]),
          ])),
          Icon(LucideIcons.chevronRight, size: 16, color: t.inkFaint),
        ]),
      ),
    );
  }
}
