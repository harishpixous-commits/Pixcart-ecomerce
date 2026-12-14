import { ChangeDetectionStrategy, Component, computed, inject, signal } from "@angular/core";
import { CheckCircle2, Download, Package, ShieldCheck, Smartphone, Store } from "lucide-angular";
import QRCode from "qrcode";
import { SiteService } from "../../core/site";
import { GetTheApp, detectDevice, type AppLinks } from "../../shared/chrome/install-app";
import { Icon } from "../../shared/ui/icon";
import { PcLink } from "../../shared/ui/link";

const STEPS = [
  "Tap Download the app. The file (about 5 to 10 MB) saves to your phone.",
  "Open the downloaded file from the notification or your Files app.",
  "If Android asks, allow “Install unknown apps” for your browser. This is normal for apps outside Google Play.",
  "Open the app and sign in with your mobile number. Your seller dashboard, orders and products are ready.",
];

const PERKS = [
  "New orders and low-stock alerts right on your phone",
  "Confirm, pack and ship orders on the go",
  "Track payouts, earnings and returns in one place",
];

@Component({
  selector: "pc-shop-sell-download-page",
  imports: [Icon, PcLink, GetTheApp],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: "contents" },
  template: `
    <div class="flex flex-col gap-4" data-testid="sell-download-page">
      <section class="overflow-hidden rounded-2xl bg-gradient-to-br from-peacock to-peacock-dark text-white">
        <div class="grid items-center gap-6 p-6 sm:p-10 lg:grid-cols-[1.2fr_1fr]">
          <div>
            <p class="mb-2 inline-flex items-center gap-2 rounded-full bg-white/15 px-3 py-1 text-sm font-semibold"><svg [pcIcon]="Store" class="h-4 w-4" /> {{ site().brand_name }} Seller</p>
            <h1 class="font-display text-3xl font-bold leading-tight sm:text-4xl">Manage your store from anywhere</h1>
            <p class="mt-3 max-w-xl text-white/85">The seller app lets you manage orders, track inventory, view earnings and handle your store, all from your phone.</p>
            <ul class="mt-4 flex flex-col gap-2 text-white/85">
              @for (t of perks; track t) {
                <li class="flex items-start gap-2"><svg [pcIcon]="CheckCircle2" class="mt-0.5 h-5 w-5 shrink-0 text-marigold" />{{ t }}</li>
              }
            </ul>
            <div class="mt-6 flex flex-wrap gap-3">
              @if (apkUrl()) {
                <a [href]="apkUrl()" download class="inline-flex h-14 items-center gap-3 rounded-2xl bg-marigold px-6 text-lg font-bold text-ink shadow-md hover:bg-marigold-dark" data-testid="download-seller-apk">
                  <svg [pcIcon]="Download" class="h-6 w-6" /> Download the app{{ version() ? " (v" + version() + ")" : "" }}
                </a>
              }
              @if (playUrl()) {
                <a [href]="playUrl()" target="_blank" rel="noopener noreferrer" class="inline-flex h-14 items-center gap-3 rounded-2xl bg-ink text-lg font-bold text-white shadow-md px-6 hover:bg-ink/90">
                  <svg [pcIcon]="Smartphone" class="h-6 w-6" /> Get it on Google Play
                </a>
              }
            </div>
            @if (!apkUrl() && !playUrl()) {
              <div class="mt-6 max-w-xl rounded-2xl bg-white p-4 text-ink shadow-lg">
                <pc-get-the-app appName="the seller app" [links]="links()" />
              </div>
            }
          </div>
          @if (device === "desktop" && qr()) {
            <div class="mx-auto flex flex-col items-center gap-3 rounded-2xl bg-white p-5 text-center text-ink shadow-lg" data-testid="seller-qr">
              <img [src]="qr()" alt="QR code that opens this page on your phone" width="200" height="200" />
              <p class="max-w-[220px] text-sm text-ink-soft">Scan with your phone's camera to download the seller app</p>
            </div>
          } @else {
            <div class="mx-auto hidden h-[360px] w-[190px] rounded-[2rem] border-[6px] border-ink/80 bg-white shadow-2xl lg:block" aria-hidden="true">
              <div class="mx-auto mt-2 h-4 w-16 rounded-full bg-ink/80"></div>
              <div class="flex flex-col gap-2 p-3">
                <div class="h-6 rounded bg-peacock"></div>
                <div class="h-20 rounded bg-marigold/40"></div>
                <div class="grid grid-cols-3 gap-2">@for (i of [0, 1, 2]; track i) {<div class="h-14 rounded bg-mist"></div>}</div>
                <div class="h-8 rounded bg-peacock/20"></div>
              </div>
            </div>
          }
        </div>
      </section>

      @if (apkUrl()) {
        <section class="rounded-xl bg-white p-5 shadow-sm ring-1 ring-black/5">
          <h2 class="mb-3 font-semibold">How to install</h2>
          <ol class="flex flex-col gap-3">
            @for (s of steps; track $index) {
              <li class="flex gap-3 text-sm">
                <span class="flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-peacock-light font-bold text-peacock">{{ $index + 1 }}</span>
                <span class="pt-1 text-ink-soft">{{ s }}</span>
              </li>
            }
          </ol>
          <p class="mt-3 flex items-start gap-2 rounded-xl bg-mist px-3 py-2 text-xs text-ink-soft">
            <svg [pcIcon]="ShieldCheck" class="mt-0.5 h-4 w-4 shrink-0 text-leaf" /> Only download the app from this page. We never ask for your bank PIN, OTP or passwords on calls.
          </p>
        </section>
      }

      <section class="flex flex-wrap items-center justify-between gap-3 rounded-xl bg-white p-5 shadow-sm ring-1 ring-black/5">
        <div class="flex items-center gap-3">
          <svg [pcIcon]="Package" class="h-6 w-6 text-peacock" />
          <div>
            <h2 class="font-semibold text-ink">Not selling yet?</h2>
            <p class="text-sm text-ink-soft">Start selling on {{ site().brand_name }} today, with zero listing fees.</p>
          </div>
        </div>
        <a pcLink="/sell" class="rounded-lg border border-line px-4 py-2 font-semibold text-peacock hover:bg-mist">Start selling</a>
      </section>
    </div>
  `,
})
export class ShopSellDownloadPage {
  protected readonly site = inject(SiteService).site;
  protected readonly CheckCircle2 = CheckCircle2;
  protected readonly Download = Download;
  protected readonly ShieldCheck = ShieldCheck;
  protected readonly Smartphone = Smartphone;
  protected readonly Store = Store;
  protected readonly Package = Package;
  protected readonly device = detectDevice().device;
  protected readonly qr = signal("");
  protected readonly steps = STEPS;
  protected readonly perks = PERKS;

  protected readonly links = computed<AppLinks | null>(() => {
    const sa = this.site().seller_app;
    return sa ? { apkUrl: sa.android_apk_url, playUrl: sa.play_store_url, appStoreUrl: sa.app_store_url, version: sa.version } : null;
  });

  protected apkUrl = computed(() => this.site().seller_app?.android_apk_url ?? "");
  protected playUrl = computed(() => this.site().seller_app?.play_store_url ?? "");
  protected version = computed(() => this.site().seller_app?.version ?? "");

  constructor() {
    QRCode.toDataURL(`${window.location.origin}/sell/download`, { margin: 1, width: 240, color: { dark: "#0B1F2A", light: "#FFFFFF" } }).then((u) => this.qr.set(u)).catch(() => {});
  }
}
