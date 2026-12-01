/*
 * Cards the shop assistant shows to customers. Every field comes from the server's customer-safe views.
 * Port of components/shop-assistant/cards.tsx: card types and <pc-shop-card-view />.
 */

import { ChangeDetectionStrategy, Component, forwardRef, inject, input, output, signal } from "@angular/core";
import { AlertTriangle, Check, ChevronRight, ExternalLink, LifeBuoy, LogIn, Package, Star, Truck } from "lucide-angular";
import { api, ApiError } from "../core/api";
import { rupees } from "../core/format";
import { Markdown } from "../shared/chrome/markdown";
import { Icon } from "../shared/ui/icon";
import { PcLink } from "../shared/ui/link";

type ProductCard = { id: string; slug: string; title: string; brand: string; image: string; price: number; mrp: number; discount_pct: number; rating_avg: number; rating_count: number; in_stock: boolean; seller_name: string };
type Step = { key: string; label: string; done: boolean };
type Pkg = {
  id: string; number: string; status: string; status_label: string; seller: string; steps: Step[];
  items: { title: string; variant: string; image: string; qty: number; amount: string }[];
  expected_delivery_at: string | null; delivered_at: string | null; cancel_reason: string; courier: string; tracking_number: string; tracking_url: string;
  can_cancel: boolean; can_return: boolean; return_by: string | null;
};
export type OrderView = {
  id: string; number: string; placed_at: string; status: string; payment: string; payment_status: string; total: string; refunded: string; link: string;
  packages: Pkg[]; refunds: { amount: string; status: string; at: string }[]; returns: { number: string; status: string; reason: string; refund_amount: string }[];
};
type OrderRow = { id: string; number: string; placed_at: string; status: string; total_text: string; item_count: number; items: { title: string; image: string; qty: number }[]; link: string };
type TicketRow = { id: string; number: string; subject: string; status_label: string; updated_at: string; link: string; last_team_reply?: { text: string; at: string } | null };

export type Card =
  | { type: "text"; text: string }
  | { type: "chips"; items: string[] }
  | { type: "products"; title: string; items: ProductCard[]; link: string }
  | { type: "order"; order: OrderView }
  | { type: "orders"; title: string; items: OrderRow[]; link: string }
  | { type: "tickets"; title: string; items: TicketRow[]; link: string }
  | { type: "returns"; title: string; returns: { number: string; status: string; reason: string; refund_amount: string; package: string; link: string }[]; refunds: { order: string; amount: string; status: string }[] }
  | { type: "article"; title: string; text: string; link: string }
  | { type: "signin"; text: string; link: string }
  | { type: "link"; text: string; link: string }
  | { type: "confirm"; action_id: string; title: string; summary: string; items: string[]; note: string; confirm_label: string; status: string; error?: string }
  | { type: "ticket_form"; category: string; categories: { code: string; label: string }[]; subject: string; message: string; order_id: string; orders: { id: string; number: string }[]; grievance: boolean; status?: string; ticket_number?: string }
  | { type: "error"; text: string };

export type Msg = { id: string; role: "user" | "assistant"; text: string; blocks: Card[]; streaming?: boolean; working?: string; status?: string };

function date(iso: string | null | undefined): string {
  if (!iso) return "";
  return new Date(iso).toLocaleDateString("en-IN", { day: "numeric", month: "short", timeZone: "Asia/Kolkata" });
}

@Component({
  selector: "pc-shop-card-view",
  imports: [Icon, PcLink, Markdown, forwardRef(() => ShopConfirm), forwardRef(() => ShopTicketForm)],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: "contents" },
  template: `
    @switch (c().type) {
      @case ("text") { <pc-markdown [source]="$any(c()).text" mdClass="text-[15px] leading-relaxed" /> }
      @case ("chips") {
        <div class="flex flex-wrap gap-1.5">
          @for (t of $any(c()).items; track t) {
            <button type="button" (click)="send.emit(t)" class="rounded-full border border-peacock/40 bg-white px-3 py-1 text-xs font-semibold text-peacock hover:bg-peacock-light">{{ t }}</button>
          }
        </div>
      }
      @case ("products") {
        @let p = $any(c());
        <div>
          @if (p.title) { <p class="mb-1.5 text-xs font-semibold text-ink-soft">{{ p.title }}</p> }
          <div class="-mx-1 flex snap-x gap-2 overflow-x-auto px-1 pb-1">
            @for (pr of p.items; track pr.id) {
              <a [pcLink]="'/p/' + pr.slug" class="w-36 shrink-0 snap-start rounded-xl border border-line bg-white p-2 hover:border-peacock">
                <img [src]="pr.image || '/icon.svg'" alt="" class="mb-1.5 h-24 w-full rounded-lg object-contain" loading="lazy" />
                <p class="line-clamp-2 text-xs font-medium leading-snug">{{ pr.title }}</p>
                <p class="mt-1 text-sm font-bold">{{ rupees(pr.price) }} @if (pr.mrp > pr.price) { <span class="text-xs font-normal text-ink-faint line-through">{{ rupees(pr.mrp) }}</span> }</p>
                <p class="flex items-center gap-1 text-[11px] text-ink-faint">
                  @if (pr.discount_pct > 0) { <span class="font-semibold text-leaf">{{ pr.discount_pct }}% off</span> }
                  @if (pr.rating_count > 0) { <span class="inline-flex items-center gap-0.5"><svg [pcIcon]="Star" class="h-3 w-3 fill-current text-marigold" />{{ pr.rating_avg.toFixed(1) }}</span> }
                  @if (!pr.in_stock) { <span class="text-vermilion">Out of stock</span> }
                </p>
              </a>
            }
          </div>
          @if (p.link && p.items.length > 1) { <a [pcLink]="p.link" class="mt-1 inline-flex items-center text-xs font-semibold text-peacock">See all results <svg [pcIcon]="ChevronRight" class="h-3 w-3" /></a> }
        </div>
      }
      @case ("order") {
        @let o = $any(c()).order;
        <div class="rounded-xl border border-line bg-white p-3 text-sm">
          <div class="flex items-start justify-between gap-2">
            <div><p class="font-semibold">Order {{ o.number }}</p><p class="text-xs text-ink-faint">Placed {{ date(o.placed_at) }} · {{ o.payment }} · {{ o.total }}</p></div>
            <span class="rounded-full bg-peacock-light px-2 py-0.5 text-xs font-semibold text-peacock">{{ o.status }}</span>
          </div>
          @for (p of o.packages; track p.id) {
            <div class="mt-3 border-t border-line pt-2">
              <div class="flex items-center justify-between text-xs">
                <span class="font-medium"><svg [pcIcon]="Package" class="mr-1 inline h-3.5 w-3.5" />Package {{ p.number.split("-").pop() }} · {{ p.seller }}</span>
                <span [class]="p.status === 'cancelled' ? 'text-vermilion' : 'text-ink-soft'">{{ p.status_label }}</span>
              </div>
              @if (p.status !== "cancelled") {
                <ol class="mt-2 flex items-center" aria-label="Progress">
                  @for (s of p.steps; track s.key; let i = $index; let last = $last) {
                    <li [class]="last ? 'flex items-center' : 'flex flex-1 items-center'" [attr.title]="s.label">
                      <span [class]="s.done ? 'flex h-4 w-4 items-center justify-center rounded-full bg-leaf text-white' : 'flex h-4 w-4 items-center justify-center rounded-full border border-line bg-white'">@if (s.done) { <svg [pcIcon]="Check" class="h-3 w-3" /> }</span>
                      @if (!last) { <span [class]="p.steps[i + 1].done ? 'h-0.5 flex-1 bg-leaf' : 'h-0.5 flex-1 bg-line'"></span> }
                    </li>
                  }
                </ol>
              }
              <div class="mt-2 flex gap-1.5">
                @for (it of p.items.slice(0, 4); track $index) {
                  <img [src]="it.image || '/icon.svg'" [alt]="it.title" [title]="it.title + ' × ' + it.qty" class="h-10 w-10 rounded border border-line object-contain" />
                }
              </div>
              @if (p.courier) {
                <p class="mt-1.5 text-xs"><svg [pcIcon]="Truck" class="mr-1 inline h-3.5 w-3.5" />{{ p.courier }}{{ p.tracking_number ? " · " + p.tracking_number : "" }}
                  @if (p.tracking_url) { <a [href]="p.tracking_url" target="_blank" rel="noopener noreferrer" class="ml-1 font-semibold text-peacock">Track <svg [pcIcon]="ExternalLink" class="inline h-3 w-3" /></a> }
                </p>
              }
              @if (p.expected_delivery_at && !["delivered", "cancelled"].includes(p.status)) { <p class="text-xs text-ink-soft">Expected by {{ date(p.expected_delivery_at) }}</p> }
              @if (p.delivered_at) { <p class="text-xs text-ink-soft">Delivered {{ date(p.delivered_at) }}{{ p.return_by ? " · return by " + date(p.return_by) : "" }}</p> }
              @if (p.cancel_reason) { <p class="text-xs text-ink-faint">{{ p.cancel_reason }}</p> }
              <div class="mt-1.5 flex flex-wrap gap-1.5">
                @if (p.can_cancel) { <button type="button" (click)="send.emit('Cancel ' + p.number)" class="rounded-full border border-line px-2.5 py-1 text-xs font-semibold hover:border-vermilion hover:text-vermilion">Cancel package</button> }
                @if (p.can_return) { <a [pcLink]="o.link" class="rounded-full border border-line px-2.5 py-1 text-xs font-semibold hover:border-peacock">Return items</a> }
              </div>
            </div>
          }
          @if (o.refunds.length > 0 || o.returns.length > 0) {
            <div class="mt-2 border-t border-line pt-2 text-xs">
              @for (r of o.refunds; track $index) { <p>Refund {{ r.amount }}: <b>{{ r.status }}</b> ({{ date(r.at) }})</p> }
              @for (r of o.returns; track r.number) { <p>Return {{ r.number }}: <b>{{ r.status }}</b>{{ r.refund_amount ? " · " + r.refund_amount : "" }}</p> }
            </div>
          }
          <a [pcLink]="o.link" class="mt-2 inline-flex items-center text-xs font-semibold text-peacock">Open order <svg [pcIcon]="ChevronRight" class="h-3 w-3" /></a>
        </div>
      }
      @case ("orders") {
        @let ol = $any(c());
        <div class="divide-y divide-line rounded-xl border border-line bg-white text-sm">
          @if (ol.title) { <p class="px-3 py-2 text-xs font-semibold text-ink-soft">{{ ol.title }}</p> }
          @for (o of ol.items; track o.id) {
            <button type="button" (click)="send.emit('Track ' + o.number)" class="flex w-full items-center gap-2 px-3 py-2 text-left hover:bg-mist/60">
              <img [src]="o.items[0]?.image || '/icon.svg'" alt="" class="h-9 w-9 rounded border border-line object-contain" />
              <span class="min-w-0 flex-1">
                <span class="block truncate font-medium">{{ o.items[0]?.title ?? o.number }}{{ o.item_count > 1 ? " +" + (o.item_count - 1) : "" }}</span>
                <span class="block text-xs text-ink-faint">{{ o.number }} · {{ date(o.placed_at) }} · {{ o.total_text }}</span>
              </span>
              <span class="text-xs font-semibold text-peacock">{{ o.status }}</span>
            </button>
          }
          @if (ol.link) { <a [pcLink]="ol.link" class="block px-3 py-2 text-xs font-semibold text-peacock">All orders</a> }
        </div>
      }
      @case ("tickets") {
        @let tl = $any(c());
        <div class="divide-y divide-line rounded-xl border border-line bg-white text-sm">
          @for (t of tl.items; track t.id) {
            <a [pcLink]="t.link" class="block px-3 py-2 hover:bg-mist/60">
              <span class="flex justify-between gap-2"><span class="truncate font-medium">{{ t.subject }}</span><span class="shrink-0 text-xs text-peacock">{{ t.status_label }}</span></span>
              <span class="block text-xs text-ink-faint">{{ t.number }} · updated {{ date(t.updated_at) }}</span>
              @if (t.last_team_reply) { <span class="mt-1 block rounded bg-mist px-2 py-1 text-xs">"{{ t.last_team_reply.text }}"</span> }
            </a>
          }
        </div>
      }
      @case ("returns") {
        @let rl = $any(c());
        <div class="rounded-xl border border-line bg-white p-3 text-sm">
          @for (r of rl.returns; track r.number) { <p class="text-xs">Return {{ r.number }} ({{ r.reason }}): <b>{{ r.status }}</b>{{ r.refund_amount ? " · " + r.refund_amount : "" }}</p> }
          @for (r of rl.refunds; track $index) { <p class="text-xs">Refund {{ r.amount }} for {{ r.order }}: <b>{{ r.status }}</b></p> }
        </div>
      }
      @case ("article") {
        @let a = $any(c());
        <div class="rounded-xl border border-line bg-white p-3 text-sm">
          <p class="font-semibold">{{ a.title }}</p>
          @if (a.text) { <pc-markdown [source]="a.text" mdClass="mt-1 text-sm text-ink-soft" /> }
          @if (a.link) { <a [pcLink]="a.link" class="mt-1 inline-flex items-center text-xs font-semibold text-peacock">Read more <svg [pcIcon]="ChevronRight" class="h-3 w-3" /></a> }
        </div>
      }
      @case ("signin") {
        @let s = $any(c());
        <a [pcLink]="s.link" class="inline-flex items-center gap-1.5 rounded-lg bg-peacock px-3 py-2 text-sm font-semibold text-white"><svg [pcIcon]="LogIn" class="h-4 w-4" />Sign in</a>
      }
      @case ("link") {
        @let l = $any(c());
        <a [pcLink]="l.link" class="inline-flex items-center gap-1 rounded-lg border border-line bg-white px-3 py-1.5 text-sm font-semibold text-peacock">{{ l.text }}<svg [pcIcon]="ChevronRight" class="h-4 w-4" /></a>
      }
      @case ("confirm") { <pc-shop-confirm [c]="$any(c())" (done)="message.emit($any($event))" /> }
      @case ("ticket_form") { <pc-shop-ticket-form [c]="$any(c())" [chatId]="chatId()" [chatHeaders]="chatHeaders()" (done)="message.emit($any($event))" /> }
      @case ("error") { <p class="flex items-center gap-1.5 text-sm text-vermilion"><svg [pcIcon]="AlertTriangle" class="h-4 w-4" />{{ $any(c()).text }}</p> }
    }
  `,
})
export class ShopCardView {
  readonly c = input.required<Card>();
  readonly chatId = input("");
  readonly chatHeaders = input<Record<string, string>>({});
  readonly send = output<string>();
  readonly message = output<Msg | null>();
  protected readonly rupees = rupees;
  protected readonly date = date;
  protected readonly Star = Star; protected readonly ChevronRight = ChevronRight; protected readonly ExternalLink = ExternalLink;
  protected readonly Package = Package; protected readonly Check = Check; protected readonly Truck = Truck;
  protected readonly LogIn = LogIn; protected readonly AlertTriangle = AlertTriangle; protected readonly LifeBuoy = LifeBuoy;
}

@Component({
  selector: "pc-shop-confirm",
  imports: [],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: "contents" },
  template: `
    <div class="rounded-xl border border-vermilion/40 bg-vermilion-light/40 p-3 text-sm">
      <p class="font-semibold">{{ c().title }}</p>
      <p class="mt-0.5 text-ink-soft">{{ c().summary }}</p>
      @if (c().note) { <p class="mt-1 text-xs text-ink-faint">{{ c().note }}</p> }
      @if (status() === "pending") {
        <div class="mt-2 flex gap-2">
          <button type="button" [disabled]="busy()" (click)="go('confirm')" class="rounded-lg bg-vermilion px-3 py-1.5 text-sm font-semibold text-white disabled:opacity-60">{{ busy() ? "Working…" : c().confirm_label }}</button>
          <button type="button" [disabled]="busy()" (click)="go('dismiss')" class="rounded-lg border border-line bg-white px-3 py-1.5 text-sm font-semibold">Keep it</button>
        </div>
      } @else {
        <p [class]="'mt-2 text-xs font-semibold ' + (status() === 'done' ? 'text-leaf' : 'text-ink-faint')">
          {{ status() === "done" ? "Done" : status() === "cancelled" ? "Kept as it is" : status() === "expired" ? "Expired" : "Not done" }}
        </p>
      }
      @if (err()) { <p class="mt-1 text-xs text-vermilion">{{ err() }}</p> }
    </div>
  `,
})
export class ShopConfirm {
  readonly c = input.required<Extract<Card, { type: "confirm" }>>();
  readonly done = output<Msg | null>();
  protected readonly status = signal("");
  protected readonly busy = signal(false);
  protected readonly err = signal("");

  constructor() {
    const c = this.c;
    setTimeout(() => this.status.set(c().status));
  }

  protected async go(kind: "confirm" | "dismiss"): Promise<void> {
    this.busy.set(true);
    this.err.set("");
    try {
      const r = await api<{ status: string; message?: Msg }>(`/api/shop-assistant/actions/${this.c().action_id}/${kind}`, { method: "POST" });
      this.status.set(r.status);
      this.done.emit(r.message ?? null);
    } catch (e) {
      this.err.set(e instanceof ApiError ? e.message : "Could not do that. Try again.");
      if (e instanceof ApiError && (e as any).status === 409) this.status.set("failed");
    } finally {
      this.busy.set(false);
    }
  }
}

@Component({
  selector: "pc-shop-ticket-form",
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: "contents" },
  template: `
    @if (sent()) {
      <p class="rounded-xl border border-leaf/40 bg-leaf-light p-3 text-sm"><svg [pcIcon]="Check" class="mr-1 inline h-4 w-4 text-leaf" />Request {{ sent() !== "sent" ? sent() : "" }} sent to our team.</p>
    } @else {
      <form class="space-y-2 rounded-xl border border-line bg-white p-3 text-sm" (submit)="$event.preventDefault(); send()">
        <p class="flex items-center gap-1.5 font-semibold"><svg [pcIcon]="LifeBuoy" class="h-4 w-4 text-peacock" />Request to our support team</p>
        <label class="block text-xs text-ink-soft">About
          <select [value]="f.category" (change)="f.category = $any($event.target).value" [class]="field">
            @for (x of c().categories; track x.code) { <option [value]="x.code">{{ x.label }}</option> }
          </select>
        </label>
        @if (c().orders.length > 0) {
          <label class="block text-xs text-ink-soft">Order (optional)
            <select [value]="f.order_id" (change)="f.order_id = $any($event.target).value" [class]="field">
              <option value="">No order</option>
              @for (o of c().orders; track o.id) { <option [value]="o.id">{{ o.number }}</option> }
            </select>
          </label>
        }
        <label class="block text-xs text-ink-soft">Subject
          <input [value]="f.subject" (input)="f.subject = $any($event.target).value" maxlength="200" [class]="field" />
        </label>
        <label class="block text-xs text-ink-soft">What happened
          <textarea [value]="f.message" (input)="f.message = $any($event.target).value" maxlength="5000" [class]="field + ' min-h-[88px]'"></textarea>
        </label>
        <label class="flex items-center gap-2 text-xs"><input type="checkbox" [checked]="f.grievance" (change)="f.grievance = $any($event.target).checked" />This is a formal grievance</label>
        @if (err()) { <p class="text-xs text-vermilion">{{ err() }}</p> }
        <button type="submit" [disabled]="busy() || f.subject.trim().length < 5 || f.message.trim().length < 10" class="w-full rounded-lg bg-peacock py-2 text-sm font-semibold text-white disabled:opacity-50">
          {{ busy() ? "Sending…" : "Send" }}
        </button>
        <p class="text-[11px] text-ink-faint">Our team replies within 48 hours. This chat is attached so you need not repeat yourself.</p>
      </form>
    }
  `,
})
export class ShopTicketForm {
  readonly c = input.required<Extract<Card, { type: "ticket_form" }>>();
  readonly chatId = input("");
  readonly chatHeaders = input<Record<string, string>>({});
  readonly done = output<Msg | null>();
  protected readonly field = "w-full rounded-lg border border-line bg-white px-2.5 py-1.5 text-sm focus:border-peacock focus:outline-none";
  protected readonly Check = Check; protected readonly LifeBuoy = LifeBuoy;
  protected f = { category: "", subject: "", message: "", order_id: "", grievance: false };
  protected readonly sent = signal("");
  protected readonly busy = signal(false);
  protected readonly err = signal("");

  constructor() {
    const c = this.c;
    setTimeout(() => {
      const v = c();
      this.f = { category: v.category, subject: v.subject, message: v.message, order_id: v.order_id, grievance: v.grievance };
      if (v.status === "sent") this.sent.set(v.ticket_number ?? "sent");
    });
  }

  protected async send(): Promise<void> {
    this.busy.set(true);
    this.err.set("");
    try {
      const r = await api<{ ticket: { number: string }; message: Msg }>(`/api/shop-assistant/sessions/${this.chatId()}/ticket`, {
        method: "POST", headers: this.chatHeaders(), body: { ...this.f, order_id: this.f.order_id || null },
      });
      this.sent.set(r.ticket.number);
      this.done.emit(r.message);
    } catch (e) {
      this.err.set(e instanceof ApiError ? e.message : "Could not send. Try again.");
    } finally {
      this.busy.set(false);
    }
  }
}
