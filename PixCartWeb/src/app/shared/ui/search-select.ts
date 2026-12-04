/*
 * Searchable single-select dropdown (Select2-style) integrated with <pc-field>.
 * Supports live filtering (by label, value, or optional keywords), keyboard navigation, and click-outside dismissal.
 */

import {
  ChangeDetectionStrategy, Component, ElementRef, OnInit, booleanAttribute, computed, inject, input, model, output, signal, viewChild,
} from "@angular/core";
import { Check, ChevronDown, Search, X } from "lucide-angular";
import { Icon } from "./icon";
import { FIELD, uid } from "./ui";

export type SearchSelectOption = string | { value: string; label: string; keywords?: string };

interface NormalizedOption {
  value: string;
  label: string;
  searchText: string;
}

@Component({
  selector: "pc-search-select",
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: "relative block w-full",
    "(document:click)": "onDocumentClick($event)",
  },
  template: `
    <button
      #triggerBtn
      type="button"
      [id]="controlId()"
      role="combobox"
      [attr.aria-expanded]="open()"
      [attr.aria-controls]="listId"
      [attr.aria-activedescendant]="activeDescendant()"
      [disabled]="disabled()"
      (click)="toggle()"
      (keydown)="onTriggerKeydown($event)"
      [class]="triggerClass()"
    >
      <span [class]="selectedOption() ? 'min-w-0 flex-1 truncate text-left text-ink' : 'min-w-0 flex-1 truncate text-left text-ink-faint'">
        {{ selectedOption()?.label || placeholder() }}
      </span>
      <span class="ml-2 flex shrink-0 items-center gap-1 text-ink-faint">
        @if (clearable() && value() && !disabled()) {
          <span
            role="button"
            tabindex="-1"
            aria-label="Clear selection"
            (click)="clear($event)"
            class="rounded p-0.5 hover:bg-mist hover:text-ink"
          >
            <svg [pcIcon]="X" class="h-3.5 w-3.5" />
          </span>
        }
        <svg [pcIcon]="ChevronDown" [class]="open() ? 'h-4 w-4 rotate-180 transition-transform' : 'h-4 w-4 transition-transform'" />
      </span>
    </button>

    @if (open()) {
      <div class="absolute left-0 right-0 top-full z-50 mt-1.5 overflow-hidden rounded-xl border border-line bg-white shadow-xl ring-1 ring-black/5">
        <div class="border-b border-line bg-mist/40 p-2">
          <div class="relative flex items-center">
            <svg [pcIcon]="Search" class="pointer-events-none absolute left-2.5 h-4 w-4 text-ink-faint" />
            <input
              #searchInput
              type="text"
              [value]="query()"
              (input)="onQuery($any($event.target).value)"
              (keydown)="onSearchKeydown($event)"
              [placeholder]="searchPlaceholder()"
              autocomplete="off"
              class="h-9 w-full rounded-lg border border-line bg-white pl-8 pr-7 text-sm text-ink placeholder:text-ink-faint focus:border-peacock focus:outline-none focus:ring-2 focus:ring-peacock/20"
            />
            @if (query()) {
              <button
                type="button"
                aria-label="Clear search"
                (click)="onQuery(''); focusSearch()"
                class="absolute right-2 rounded p-0.5 text-ink-faint hover:text-ink"
              >
                <svg [pcIcon]="X" class="h-3.5 w-3.5" />
              </button>
            }
          </div>
        </div>

        <ul
          #listboxEl
          [id]="listId"
          role="listbox"
          class="max-h-60 overflow-y-auto py-1"
        >
          @for (opt of filtered(); track opt.value; let i = $index) {
            <li
              [id]="optionId(i)"
              role="option"
              [attr.aria-selected]="opt.value === value()"
              (mouseenter)="activeIndex.set(i)"
              (click)="select(opt.value)"
              [class]="optionClass(opt.value === value(), i === activeIndex())"
            >
              <span class="min-w-0 flex-1 truncate">{{ opt.label }}</span>
              @if (opt.value === value()) {
                <svg [pcIcon]="Check" class="h-4 w-4 shrink-0 text-peacock" />
              }
            </li>
          } @empty {
            <li class="px-3 py-4 text-center text-sm text-ink-faint">{{ emptyText() }}</li>
          }
        </ul>
      </div>
    }
  `,
})
export class SearchSelect implements OnInit {
  readonly options = input.required<readonly SearchSelectOption[]>();
  readonly value = model<string>("");
  readonly placeholder = input("Select an option...");
  readonly searchPlaceholder = input("Search...");
  readonly emptyText = input("No results found");
  readonly invalid = input(false, { transform: booleanAttribute });
  readonly disabled = input(false, { transform: booleanAttribute });
  readonly clearable = input(false, { transform: booleanAttribute });
  readonly changed = output<string>();

  private readonly hostEl = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly field = inject(FIELD, { optional: true });
  private readonly searchInput = viewChild<ElementRef<HTMLInputElement>>("searchInput");
  private readonly triggerBtn = viewChild<ElementRef<HTMLButtonElement>>("triggerBtn");
  private readonly listboxEl = viewChild<ElementRef<HTMLUListElement>>("listboxEl");

  protected readonly listId = uid("pc-ss-list");
  protected readonly controlId = signal(uid("pc-ss"));
  protected readonly open = signal(false);
  protected readonly query = signal("");
  protected readonly activeIndex = signal(0);

  protected readonly Search = Search;
  protected readonly ChevronDown = ChevronDown;
  protected readonly Check = Check;
  protected readonly X = X;

  protected readonly normalized = computed<NormalizedOption[]>(() =>
    this.options().map((o) =>
      typeof o === "string"
        ? { value: o, label: o, searchText: o.toLowerCase() }
        : { value: o.value, label: o.label, searchText: `${o.label} ${o.value} ${o.keywords ?? ""}`.toLowerCase() },
    ),
  );

  protected readonly selectedOption = computed(() => {
    const v = this.value();
    if (!v) return null;
    return this.normalized().find((o) => o.value === v) ?? { value: v, label: v, searchText: v.toLowerCase() };
  });

  protected readonly filtered = computed(() => {
    const q = this.query().trim().toLowerCase();
    const list = this.normalized();
    if (!q) return list;
    return list.filter((o) => o.searchText.includes(q));
  });

  protected readonly activeDescendant = computed(() =>
    this.open() && this.filtered().length > 0 ? this.optionId(this.activeIndex()) : null,
  );

  ngOnInit(): void {
    if (this.field) this.controlId.set(this.field.controlId());
  }

  protected optionId(index: number): string {
    return `${this.listId}-opt-${index}`;
  }

  protected triggerClass(): string {
    const base =
      "flex h-10 w-full items-center rounded-lg border bg-white px-3 text-[15px] transition-colors focus:border-peacock focus:outline-none focus:ring-2 focus:ring-peacock/20 disabled:cursor-not-allowed disabled:bg-mist";
    const border = this.invalid() ? "border-vermilion" : this.open() ? "border-peacock ring-2 ring-peacock/20" : "border-line";
    return `${base} ${border}`;
  }

  protected optionClass(selected: boolean, active: boolean): string {
    if (selected) return "flex cursor-pointer items-center gap-2 bg-peacock-light/70 px-3 py-2 text-sm font-semibold text-peacock";
    if (active) return "flex cursor-pointer items-center gap-2 bg-mist px-3 py-2 text-sm text-ink";
    return "flex cursor-pointer items-center gap-2 px-3 py-2 text-sm text-ink hover:bg-mist";
  }

  protected toggle(): void {
    if (this.disabled()) return;
    if (this.open()) this.close();
    else this.openDropdown();
  }

  private openDropdown(): void {
    this.query.set("");
    const idx = Math.max(0, this.normalized().findIndex((o) => o.value === this.value()));
    this.activeIndex.set(idx);
    this.open.set(true);
    setTimeout(() => {
      this.focusSearch();
      this.scrollActiveIntoView();
    });
  }

  protected close(): void {
    this.open.set(false);
    this.query.set("");
  }

  protected focusSearch(): void {
    this.searchInput()?.nativeElement.focus();
  }

  protected onQuery(val: string): void {
    this.query.set(val);
    this.activeIndex.set(0);
  }

  protected select(val: string): void {
    this.value.set(val);
    this.changed.emit(val);
    this.close();
    this.triggerBtn()?.nativeElement.focus();
  }

  protected clear(e: Event): void {
    e.stopPropagation();
    this.value.set("");
    this.changed.emit("");
  }

  protected onTriggerKeydown(e: KeyboardEvent): void {
    if (this.disabled()) return;
    if (e.key === "ArrowDown" || e.key === "ArrowUp" || e.key === "Enter" || e.key === " ") {
      e.preventDefault();
      if (!this.open()) this.openDropdown();
    }
  }

  protected onSearchKeydown(e: KeyboardEvent): void {
    const list = this.filtered();
    if (e.key === "ArrowDown") {
      e.preventDefault();
      if (list.length > 0) {
        this.activeIndex.set((this.activeIndex() + 1) % list.length);
        this.scrollActiveIntoView();
      }
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      if (list.length > 0) {
        this.activeIndex.set((this.activeIndex() - 1 + list.length) % list.length);
        this.scrollActiveIntoView();
      }
    } else if (e.key === "Enter") {
      e.preventDefault();
      const opt = list[this.activeIndex()];
      if (opt) this.select(opt.value);
    } else if (e.key === "Escape") {
      e.preventDefault();
      this.close();
      this.triggerBtn()?.nativeElement.focus();
    } else if (e.key === "Tab") {
      this.close();
    }
  }

  protected onDocumentClick(e: Event): void {
    if (!this.open()) return;
    const target = e.target as Node | null;
    if (target && !this.hostEl.contains(target)) this.close();
  }

  private scrollActiveIntoView(): void {
    const listEl = this.listboxEl()?.nativeElement;
    const activeEl = listEl?.querySelector<HTMLElement>(`#${this.optionId(this.activeIndex())}`);
    activeEl?.scrollIntoView({ block: "nearest" });
  }
}
