/* Admin → Listings: the review queue for new and edited listings, by status. Port of frontend/src/app/admin/products/page.tsx. */

import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal } from "@angular/core";
import { Router } from "@angular/router";
import { api, quietly } from "../../core/api";
import { dateTime, rupees } from "../../core/format";
import type { Paged } from "../../core/types";
import { ExportButton } from "../../shared/portal/export-button";
import { PageHeader, Table, Tabs } from "../../shared/portal-shell";
import { PcLink } from "../../shared/ui/link";
import { PageLoader } from "../../shared/ui/page-loader";
import { EmptyState, Input, Pagination, ProductImage, StatusPill } from "../../shared/ui/ui";
import { searchParam } from "../shared/admin-helpers";

type Row = { id: string; title: string; slug: string; status: string; seller_name: string; image: string; price_from: number; mrp_from: number; submitted_at: string | null };
type Data = Paged<Row> & { status_counts?: Record<string, number> };
type BulkResult = { action: string; succeeded: number; skipped: number };

const TABS = [["pending", "To review"], ["approved", "Live"], ["rejected", "Rejected"], ["draft", "Drafts"], ["archived", "Archived"], ["", "All"]];

@Component({
  selector: "pc-admin-products-page",
  imports: [PageHeader, Table, Tabs, ExportButton, PcLink, PageLoader, EmptyState, Input, Pagination, ProductImage, StatusPill],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: "block" },
  template: `
    <div>
      <pc-page-header title="Listings" sub="Approve new listings and edited content before customers see them." [withActions]="true">
        <pc-export-button actions scope="admin" name="products" [status]="status() || undefined" [dated]="false" />
      </pc-page-header>
      <pc-tabs [value]="status()" (valueChange)="tab($event)" [items]="tabs()" />
      <input pcInput placeholder="Search titles" [value]="q()" (input)="q.set($any($event.target).value); page.set(1)" class="mb-3 max-w-sm" aria-label="Search listings" />
      @if (selected().size > 0) {
        <div class="mb-3 flex items-center gap-3 rounded-lg border border-peacock/20 bg-peacock/5 px-4 py-2">
          <span class="text-sm font-medium">{{ selected().size }} selected</span>
          @if (status() === 'pending') {
            <button class="rounded bg-leaf px-3 py-1 text-sm text-white" (click)="bulkApprove()">Approve</button>
          }
          <button class="rounded bg-vermilion px-3 py-1 text-sm text-white" (click)="bulkReject()">Reject</button>
          <button class="ml-auto text-sm text-ink/60" (click)="clearSelection()">Clear</button>
        </div>
      }
      @if (!d()) {
        <pc-page-loader />
      } @else if (d()!.items.length === 0) {
        <pc-empty-state title="Nothing to review" [hasAction]="false" />
      } @else {
        <pc-table [head]="['', 'Listing', 'Seller', 'Price', 'Submitted', 'Status']">
          @for (p of d()!.items; track p.id) {
            <tr class="hover:bg-mist/60" [class.bg-peacock/5]="selected().has(p.id)">
              <td class="w-10 px-2 py-3"><input type="checkbox" [checked]="selected().has(p.id)" (change)="toggleSelect(p.id)" aria-label="Select listing" /></td>
              <td class="px-4 py-3">
                <a [pcLink]="'/admin/products/' + p.id" class="flex items-center gap-3">
                  <pc-product-image [src]="p.image" alt="" imgClass="h-12 w-12 shrink-0" />
                  <span class="line-clamp-2 font-medium text-peacock hover:underline">{{ p.title }}</span>
                </a>
              </td>
              <td class="px-4 py-3">{{ p.seller_name }}</td>
              <td class="px-4 py-3">{{ rupees(p.price_from) }}</td>
              <td class="px-4 py-3 text-sm">{{ dateTime(p.submitted_at) }}</td>
              <td class="px-4 py-3"><pc-status-pill [status]="p.status" /></td>
            </tr>
          }
        </pc-table>
        <pc-pagination [page]="d()!.page" [pageSize]="d()!.page_size" [total]="d()!.total" (pageChange)="page.set($event)" />
      }
    </div>
  `,
})
export class AdminProductsPage {
  private readonly router = inject(Router);
  protected readonly rupees = rupees;
  protected readonly dateTime = dateTime;
  private readonly statusParam = searchParam("status");
  private readonly sellerParam = searchParam("seller_id");
  protected readonly status = computed(() => this.statusParam() ?? "pending");
  private readonly sellerId = computed(() => this.sellerParam() ?? undefined);
  protected readonly q = signal("");
  protected readonly page = signal(1);
  protected readonly d = signal<Data | null>(null);
  protected readonly selected = signal<Set<string>>(new Set());
  private bulkBusy = false;
  protected readonly tabs = computed(() => {
    const c = this.d()?.status_counts ?? {};
    return TABS.map(([v, l]) => ({ value: v, label: l, count: v ? c[v] ?? 0 : undefined }));
  });

  constructor() {
    let t: ReturnType<typeof setTimeout> | undefined;
    effect(() => {
      const status = this.status(), q = this.q(), page = this.page(), seller_id = this.sellerId();
      clearTimeout(t);
      t = setTimeout(() => api<Data>("/api/admin/products", { query: { status: status || undefined, q, page, seller_id } }).then((x) => this.d.set(x)).catch(quietly), q ? 250 : 0);
    });
    inject(DestroyRef).onDestroy(() => clearTimeout(t));
  }

  protected clearSelection(): void {
    this.selected.set(new Set<string>());
  }

  protected tab(v: string): void {
    this.page.set(1);
    this.clearSelection();
    const sellerId = this.sellerId();
    void this.router.navigateByUrl(`/admin/products?status=${v}${sellerId ? `&seller_id=${sellerId}` : ""}`);
  }

  protected toggleSelect(id: string): void {
    const s = new Set(this.selected());
    s.has(id) ? s.delete(id) : s.add(id);
    this.selected.set(s);
  }

  protected async bulkApprove(): Promise<void> {
    if (this.bulkBusy) return;
    this.bulkBusy = true;
    try {
      const r = await api<BulkResult>("/api/admin/products/bulk-action", { method: "POST", body: { action: "approve", product_ids: [...this.selected()] } });
      this.clearSelection();
      this.page.set(this.page());
      alert(`Approved ${r.succeeded} listing(s)${r.skipped ? `, ${r.skipped} skipped` : ""}`);
    } catch { /* quietly */ } finally { this.bulkBusy = false; }
  }

  protected async bulkReject(): Promise<void> {
    if (this.bulkBusy) return;
    const reason = prompt("Reason for rejecting:");
    if (!reason || reason.trim().length < 5) return;
    this.bulkBusy = true;
    try {
      const r = await api<BulkResult>("/api/admin/products/bulk-action", { method: "POST", body: { action: "reject", product_ids: [...this.selected()], reason: reason.trim() } });
      this.clearSelection();
      this.page.set(this.page());
      alert(`Rejected ${r.succeeded} listing(s)${r.skipped ? `, ${r.skipped} skipped` : ""}`);
    } catch { /* quietly */ } finally { this.bulkBusy = false; }
  }
}
