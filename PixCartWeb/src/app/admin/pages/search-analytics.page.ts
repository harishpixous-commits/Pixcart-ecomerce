import { DecimalPipe } from "@angular/common";
import { ChangeDetectionStrategy, Component, effect, signal } from "@angular/core";
import { api, quietly } from "../../core/api";
import { PageHeader, Table } from "../../shared/portal-shell";
import { PageLoader } from "../../shared/ui/page-loader";
import { Input } from "../../shared/ui/ui";

type QueryRow = { query: string; count: number };
type Data = {
  days: number;
  total_searches: number;
  zero_result_searches: number;
  converted_searches: number;
  zero_result_rate: number;
  conversion_rate: number;
  top_queries: QueryRow[];
  zero_result_queries: QueryRow[];
};

@Component({
  selector: "pc-admin-search-analytics-page",
  imports: [DecimalPipe, PageHeader, Table, PageLoader, Input],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: "flex flex-col gap-4" },
  template: `
    <pc-page-header title="Search analytics" sub="See what shoppers are searching for, which queries return nothing, and conversion trends." />
    <div class="flex items-center gap-3">
      <label class="text-sm font-medium text-ink-soft">Period</label>
      <select class="rounded-lg border border-line bg-white px-3 py-1.5 text-sm" [value]="days()" (change)="days.set(+$any($event.target).value)">
        <option value="7">Last 7 days</option>
        <option value="14">Last 14 days</option>
        <option value="30">Last 30 days</option>
        <option value="90">Last 90 days</option>
      </select>
    </div>
    @if (!d()) {
      <pc-page-loader />
    } @else {
      <div class="grid gap-4 sm:grid-cols-4">
        <div class="rounded-xl bg-white p-4">
          <p class="text-sm text-ink-soft">Total searches</p>
          <p class="text-2xl font-semibold">{{ d()!.total_searches | number }}</p>
        </div>
        <div class="rounded-xl bg-white p-4">
          <p class="text-sm text-ink-soft">Zero-result rate</p>
          <p class="text-2xl font-semibold" [class.text-vermilion]="d()!.zero_result_rate > 20">{{ d()!.zero_result_rate }}%</p>
          <p class="text-xs text-ink-faint">{{ d()!.zero_result_searches | number }} queries</p>
        </div>
        <div class="rounded-xl bg-white p-4">
          <p class="text-sm text-ink-soft">Conversion rate</p>
          <p class="text-2xl font-semibold text-leaf">{{ d()!.conversion_rate }}%</p>
          <p class="text-xs text-ink-faint">{{ d()!.converted_searches | number }} converted</p>
        </div>
        <div class="rounded-xl bg-white p-4">
          <p class="text-sm text-ink-soft">Avg. searches / day</p>
          <p class="text-2xl font-semibold">{{ avg() | number:'1.0-0' }}</p>
        </div>
      </div>
      <div class="grid gap-4 lg:grid-cols-2">
        <section class="rounded-xl bg-white p-4">
          <h3 class="mb-3 font-semibold">Top searches</h3>
          @if (d()!.top_queries.length === 0) {
            <p class="text-sm text-ink-soft">No search queries recorded yet.</p>
          } @else {
            <pc-table [head]="['#', 'Query', 'Count']">
              @for (q of d()!.top_queries; track q.query; let i = $index) {
                <tr>
                  <td class="px-4 py-2 text-ink-faint">{{ i + 1 }}</td>
                  <td class="px-4 py-2 font-medium">{{ q.query }}</td>
                  <td class="px-4 py-2">{{ q.count | number }}</td>
                </tr>
              }
            </pc-table>
          }
        </section>
        <section class="rounded-xl bg-white p-4">
          <h3 class="mb-3 font-semibold text-vermilion">Zero-result searches</h3>
          <p class="mb-3 text-sm text-ink-soft">Queries that returned no products. Consider adding synonyms, checking spelling mappings, or adding new products.</p>
          @if (d()!.zero_result_queries.length === 0) {
            <p class="text-sm text-ink-soft">No zero-result searches recorded.</p>
          } @else {
            <pc-table [head]="['#', 'Query', 'Count']">
              @for (q of d()!.zero_result_queries; track q.query; let i = $index) {
                <tr>
                  <td class="px-4 py-2 text-ink-faint">{{ i + 1 }}</td>
                  <td class="px-4 py-2 font-medium">{{ q.query }}</td>
                  <td class="px-4 py-2">{{ q.count | number }}</td>
                </tr>
              }
            </pc-table>
          }
        </section>
      </div>
    }
  `,
})
export class AdminSearchAnalyticsPage {
  days = signal(30);
  d = signal<Data | null>(null);
  avg = signal(0);

  constructor() {
    effect(() => {
      const days = this.days();
      this.d.set(null);
      api<Data>("/api/admin/analytics/search", { query: { days } })
        .then((data) => {
          this.d.set(data);
          this.avg.set(days > 0 ? data.total_searches / days : 0);
        })
        .catch(quietly);
    });
  }
}
