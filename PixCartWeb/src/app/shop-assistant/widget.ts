/*
 * The shop assistant chat panel: a streaming chat for customers (and guests) with voice I/O, quick replies, feedback
 * and 12 card types. Opens when ShopAssistantState.open is true; closed by the × button or Esc. Guest sessions get
 * a generated key stored in localStorage so a returning visitor keeps their history.
 * Port of components/shop-assistant/widget.tsx: <pc-shop-assistant-panel />.
 */

import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, effect, inject, signal, untracked, viewChild } from "@angular/core";
import {
  ChevronDown, MessageCircle, Mic, MicOff, Send, Square, ThumbsDown, ThumbsUp, X,
} from "lucide-angular";
import { api, ApiError, streamPost } from "../core/api";
import { SessionService } from "../core/session";
import { listen, type Listener, Speaker, speakable, speechSupported } from "../core/speech";
import { Icon } from "../shared/ui/icon";
import { ShopAssistantState } from "../themes/shop-frame";
import { type Card, type Msg, ShopCardView } from "./cards";

type Config = {
  enabled: boolean; switched_on: boolean; allow_guests: boolean; name: string; greeting: string; quick_replies: string[];
  voice: { enabled: boolean; languages: { code: string; label: string }[]; default_language: string; speak_replies: boolean; rate: number; pitch: number; voice_name: string; auto_listen: boolean };
};

const store = {
  get(k: string) { try { return localStorage.getItem(k); } catch { return null; } },
  set(k: string, v: string) { try { localStorage.setItem(k, v); } catch { /* private mode */ } },
};

function chatKey(): string {
  let k = store.get("pc-chat-key");
  if (!k) { k = crypto.randomUUID(); store.set("pc-chat-key", k); }
  return k;
}

@Component({
  selector: "pc-shop-assistant-panel",
  imports: [Icon, ShopCardView],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: "contents" },
  template: `
    @if (state.open()) {
      <section aria-label="Help assistant" class="fixed inset-x-2 bottom-2 top-16 z-50 flex flex-col overflow-hidden rounded-2xl border border-line bg-[#F6F8F9] shadow-2xl sm:inset-auto sm:bottom-5 sm:right-5 sm:h-[min(680px,calc(100vh-6rem))] sm:w-[400px]">
        <header class="flex items-center gap-2 border-b border-line bg-white px-3 py-2">
          <span class="grid h-8 w-8 place-items-center rounded-full bg-peacock text-white"><svg [pcIcon]="MessageCircle" class="h-4 w-4" /></span>
          <div class="min-w-0 flex-1">
            <p class="truncate font-semibold leading-tight">{{ config()?.name ?? "Help" }}</p>
            @if (busy()) { <p class="text-xs text-ink-faint">Typing…</p> }
          </div>
          <button type="button" (click)="close()" aria-label="Close" title="Close" class="grid h-9 w-9 shrink-0 place-items-center rounded-lg text-ink-soft hover:bg-mist"><svg [pcIcon]="X" class="h-4 w-4" /></button>
        </header>

        <div #list class="flex min-h-0 flex-1 flex-col gap-3 overflow-y-auto px-3 py-4" aria-live="polite">
          @if (msgs().length === 0 && config()) {
            <div class="m-auto flex max-w-xs flex-col items-center gap-3 text-center">
              <span class="grid h-12 w-12 place-items-center rounded-2xl bg-peacock-light text-peacock"><svg [pcIcon]="MessageCircle" class="h-6 w-6" /></span>
              @if (config()!.greeting) { <p class="text-sm text-ink-soft">{{ config()!.greeting }}</p> }
              <div class="flex flex-wrap justify-center gap-2">
                @for (q of config()!.quick_replies; track q) {
                  <button (click)="submit(q)" class="rounded-full border border-line bg-white px-3 py-1.5 text-sm hover:border-peacock">{{ q }}</button>
                }
              </div>
            </div>
          }
          @for (m of msgs(); track m.id) {
            <article [class]="m.role === 'user' ? 'ml-auto max-w-[85%]' : 'group/msg min-w-0'">
              @if (m.role === "user") {
                <div class="rounded-2xl rounded-br-md bg-peacock px-3.5 py-2 text-white">
                  <p class="whitespace-pre-wrap text-[15px]">{{ m.text }}</p>
                </div>
              } @else {
                <div class="flex flex-col gap-2">
                  @for (b of m.blocks; track $index; let last = $last) {
                    <pc-shop-card-view [c]="b" [chatId]="sessionId()" [chatHeaders]="headers()" (send)="submit($event)" (message)="onCardMsg($event)" />
                  }
                  @if (m.streaming) {
                    <p class="flex items-center gap-2 text-sm text-ink-soft" role="status">
                      <span class="flex gap-1" aria-hidden="true">@for (i of dots; track i) {<span class="h-1.5 w-1.5 animate-bounce rounded-full bg-peacock" [style.animation-delay]="i * 120 + 'ms'"></span>}</span>
                      {{ m.working ? m.working + "…" : "" }}
                    </p>
                  }
                  @if (!m.streaming && m.text && !m.id.startsWith("a-")) {
                    <div class="flex items-center gap-1 opacity-0 transition group-hover/msg:opacity-100">
                      <button (click)="feedback(m, 'up')" aria-label="Helpful" [class]="'rounded p-1 hover:bg-mist ' + (m.status === 'up' ? 'text-leaf' : 'text-ink-faint')">
                        <svg [pcIcon]="ThumbsUp" class="h-3.5 w-3.5" />
                      </button>
                      <button (click)="feedback(m, 'down')" aria-label="Not helpful" [class]="'rounded p-1 hover:bg-mist ' + (m.status === 'down' ? 'text-vermilion' : 'text-ink-faint')">
                        <svg [pcIcon]="ThumbsDown" class="h-3.5 w-3.5" />
                      </button>
                    </div>
                  }
                </div>
              }
            </article>
          }
        </div>

        @if (error()) {
          <p class="border-t border-line bg-vermilion-light px-3 py-1.5 text-sm text-vermilion" role="alert">{{ error() }}
            <button class="float-right" (click)="error.set('')" aria-label="Dismiss">&times;</button>
          </p>
        }

        <form class="border-t border-line bg-white p-2" (submit)="$event.preventDefault(); submit()">
          <div class="flex items-end gap-1">
            <textarea id="shop-assistant-input" rows="1" [value]="input()" (input)="input.set($any($event.target).value)"
              [placeholder]="dictating() ? 'Listening…' : 'Ask a question…'" (keydown)="onKey($event)"
              class="max-h-32 min-h-[40px] flex-1 resize-none rounded-xl border border-line px-3 py-2 text-[15px] outline-none focus:border-peacock"
              style="field-sizing: content" aria-label="Message"></textarea>
            @if (canVoice()) {
              <button type="button" (click)="toggleDictation()" [attr.aria-label]="dictating() ? 'Stop dictation' : 'Dictate'" [attr.aria-pressed]="dictating()"
                [class]="'grid h-10 w-10 shrink-0 place-items-center rounded-xl ' + (dictating() ? 'bg-vermilion text-white' : 'text-ink-soft hover:bg-mist')">
                <svg [pcIcon]="dictating() ? MicOff : Mic" class="h-4 w-4" />
              </button>
            }
            @if (busy()) {
              <button type="button" (click)="abort?.abort()" aria-label="Stop" class="grid h-10 w-10 place-items-center rounded-xl bg-ink text-white"><svg [pcIcon]="Square" class="h-4 w-4" /></button>
            } @else {
              <button type="submit" [disabled]="!input().trim()" aria-label="Send" class="grid h-10 w-10 place-items-center rounded-xl bg-peacock text-white disabled:opacity-40"><svg [pcIcon]="Send" class="h-4 w-4" /></button>
            }
          </div>
        </form>
      </section>
    }
  `,
})
export class ShopAssistantPanel {
  protected readonly state = inject(ShopAssistantState);
  private readonly session = inject(SessionService);
  protected readonly MessageCircle = MessageCircle; protected readonly X = X; protected readonly Send = Send;
  protected readonly Square = Square; protected readonly Mic = Mic; protected readonly MicOff = MicOff;
  protected readonly ThumbsUp = ThumbsUp; protected readonly ThumbsDown = ThumbsDown; protected readonly ChevronDown = ChevronDown;
  protected readonly dots = [0, 1, 2];

  protected readonly config = signal<Config | null>(null);
  protected readonly sessionId = signal("");
  protected readonly msgs = signal<Msg[]>([]);
  protected readonly input = signal("");
  protected readonly busy = signal(false);
  protected readonly error = signal("");
  protected readonly dictating = signal(false);
  protected abort: AbortController | null = null;
  private dict: Listener | null = null;
  private speaker: Speaker | null = null;
  private readonly list = viewChild<ElementRef<HTMLDivElement>>("list");
  private readonly sup = speechSupported();
  private handsFreePending = false;

  protected readonly headers = signal<Record<string, string>>({});

  protected canVoice(): boolean {
    return !!this.config()?.voice?.enabled && this.sup.listen;
  }

  constructor() {
    effect(() => {
      if (!this.state.open()) return;
      if (untracked(this.config)) return;
      untracked(() => this.init());
    });

    effect(() => {
      this.msgs();
      const el = this.list()?.nativeElement;
      if (el) setTimeout(() => el.scrollTo({ top: el.scrollHeight, behavior: "smooth" }));
    });

    const onOpen = (e: Event) => {
      const d = (e as CustomEvent<{ text?: string }>).detail ?? {};
      this.state.open.set(true);
      if (d.text) this.input.set(d.text);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape" && this.state.open()) this.close();
    };
    window.addEventListener("shop-assistant:open", onOpen);
    window.addEventListener("keydown", onKey);
    inject(DestroyRef).onDestroy(() => {
      window.removeEventListener("shop-assistant:open", onOpen);
      window.removeEventListener("keydown", onKey);
      this.abort?.abort();
      this.dict?.abort();
      this.speaker?.cancel();
    });
  }

  private async init(): Promise<void> {
    try {
      const cfg = await api<Config>("/api/shop-assistant/config");
      this.config.set(cfg);
      if (!cfg.switched_on) { this.state.open.set(false); return; }

      const isGuest = !this.session.user();
      if (isGuest && !cfg.allow_guests) { this.state.open.set(false); return; }

      const key = isGuest ? chatKey() : "";
      const hdrs: Record<string, string> = key ? { "X-Chat-Key": key } : {};
      this.headers.set(hdrs);

      const existing = store.get("pc-chat-session");
      if (existing) {
        try {
          const r = await api<{ id: string; messages: Msg[] }>(`/api/shop-assistant/sessions/${existing}`, { headers: hdrs });
          this.sessionId.set(r.id);
          this.msgs.set(r.messages);
          return;
        } catch { store.set("pc-chat-session", ""); }
      }

      const r = await api<{ id: string }>("/api/shop-assistant/sessions", { method: "POST", headers: hdrs });
      this.sessionId.set(r.id);
      store.set("pc-chat-session", r.id);
    } catch (e) {
      this.error.set(e instanceof ApiError ? e.message : "Could not start the assistant");
    }
  }

  protected close(): void {
    this.abort?.abort();
    this.dict?.abort();
    this.speaker?.cancel();
    this.state.open.set(false);
  }

  private async send(text: string, voice: boolean): Promise<void> {
    if (!text.trim() || !this.sessionId()) return;
    this.error.set("");
    this.busy.set(true);
    const id = this.sessionId();
    const hdrs = this.headers();
    try {
      const userMsg: Msg = { id: `u-${Date.now()}`, role: "user", text, blocks: [] };
      const draft: Msg = { id: `a-${Date.now()}`, role: "assistant", text: "", blocks: [], streaming: true, working: "Thinking" };
      this.msgs.update((m) => [...m, userMsg, draft]);
      const ac = new AbortController();
      this.abort = ac;
      let shouldSpeak = voice && this.config()?.voice?.speak_replies;
      if (shouldSpeak) {
        const v = this.config()!.voice;
        this.speaker = new Speaker({
          lang: v.default_language, rate: v.rate, pitch: v.pitch, voiceName: v.voice_name,
          onIdle: () => {
            if (this.handsFreePending && this.config()?.voice?.auto_listen) {
              this.handsFreePending = false;
              this.toggleDictation();
            }
          },
        });
      }
      const patch = (fn: (m: Msg) => Msg) => this.msgs.update((all) => all.map((m) => (m.id === draft.id ? fn(m) : m)));
      await streamPost(`/api/shop-assistant/sessions/${id}/messages`,
        { text, voice },
        (ev) => {
          const t = ev["type"] as string;
          if (t === "start") {
            const old = draft.id;
            draft.id = String(ev["message_id"]);
            this.msgs.update((all) => all.map((m) => (m.id === old ? { ...m, id: draft.id } : m)));
          } else if (t === "tool") patch((m) => ({ ...m, working: String(ev["label"] || "Working") }));
          else if (t === "text") {
            const delta = String(ev["delta"] ?? "");
            if (shouldSpeak) this.speaker?.feed(delta);
            patch((m) => {
              const blocks = [...m.blocks];
              const last = blocks[blocks.length - 1];
              if (last && last.type === "text") blocks[blocks.length - 1] = { type: "text", text: (last as { type: "text"; text: string }).text + delta };
              else blocks.push({ type: "text", text: delta });
              return { ...m, blocks, text: m.text + delta, working: "" };
            });
          } else if (t === "card") patch((m) => ({ ...m, blocks: [...m.blocks, ev["card"] as Card] }));
          else if (t === "error") patch((m) => ({ ...m, blocks: [...m.blocks, { type: "error", text: String(ev["message"]) } as Card], streaming: false, working: "" }));
          else if (t === "done") {
            const final = { ...(ev["message"] as Msg), streaming: false };
            patch(() => final);
          }
        }, ac.signal, hdrs);
      patch((m) => ({ ...m, streaming: false, working: "" }));
      if (shouldSpeak) { this.speaker?.flush(); this.handsFreePending = true; }
    } catch (e) {
      if ((e as Error).name === "AbortError") {
        this.msgs.update((all) => all.map((m) => (m.streaming ? { ...m, streaming: false, working: "", blocks: [...m.blocks, { type: "text", text: "\n\n_Stopped._" } as Card] } : m)));
      } else {
        this.error.set(e instanceof ApiError ? e.message : "Could not get an answer. Try again.");
        this.msgs.update((all) => all.filter((m) => !m.streaming));
      }
    } finally {
      this.abort = null;
      this.busy.set(false);
    }
  }

  protected submit(text = this.input()): void {
    const t = text.trim();
    if (!t) return;
    this.input.set("");
    if (this.busy()) return;
    void this.send(t, this.dictating());
  }

  protected onKey(e: KeyboardEvent): void {
    if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); this.submit(); }
  }

  protected async feedback(m: Msg, vote: "up" | "down"): Promise<void> {
    const current = m.status === vote ? "" : vote;
    this.msgs.update((all) => all.map((x) => (x.id === m.id ? { ...x, status: current || undefined } : x)));
    try {
      await api(`/api/shop-assistant/messages/${m.id}/feedback`, { method: "POST", headers: this.headers(), body: { vote: current || null } });
    } catch { /* silent */ }
  }

  protected toggleDictation(): void {
    if (this.dictating()) { this.dict?.stop(); return; }
    const lang = this.config()?.voice?.default_language ?? "en-IN";
    const base = this.input() ? this.input() + " " : "";
    const l = listen(lang, {
      onText: (t) => this.input.set(base + t),
      onEnd: (err) => {
        this.dictating.set(false);
        this.dict = null;
        if (err && err !== "no-speech" && err !== "aborted") this.error.set(`Microphone: ${err}`);
      },
    }, { continuous: true });
    if (!l) { this.error.set("This browser cannot take dictation. Use Chrome or Edge."); return; }
    this.dict = l;
    this.dictating.set(true);
  }

  protected onCardMsg(m: Msg | null): void {
    if (m) this.msgs.update((all) => [...all, m]);
  }
}
