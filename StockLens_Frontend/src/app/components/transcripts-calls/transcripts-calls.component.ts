import { Component, Input, OnInit, inject, signal, computed } from '@angular/core';
import { CommonModule } from '@angular/common';
import { RouterModule } from '@angular/router';
import { HeaderComponent } from '../header/header.component';
import { StockTranscriptService } from '../../services/stock-transcript.service';
import {
  StockTranscriptItem,
  TRACKED_TRANSCRIPT_COMPANIES,
  TrackedTranscriptCompany
} from '../../models/stock-transcript.model';

export interface TranscriptDateGroup {
  dateKey: string;
  dateHeader: string;
  items: StockTranscriptItem[];
}

@Component({
  selector: 'app-transcripts-calls',
  standalone: true,
  imports: [CommonModule, RouterModule, HeaderComponent],
  templateUrl: './transcripts-calls.component.html',
  styleUrls: ['./transcripts-calls.component.css']
})
export class TranscriptsCallsComponent implements OnInit {
  @Input() embedded = false;

  private readonly transcriptService = inject(StockTranscriptService);

  readonly trackedCompanies: TrackedTranscriptCompany[] = TRACKED_TRANSCRIPT_COMPANIES;

  allTranscripts = signal<StockTranscriptItem[]>([]);
  selectedSymbol = signal<string>('ALL');
  isLoading = signal<boolean>(true);
  isSyncing = signal<boolean>(false);
  errorMessage = signal<string | null>(null);
  syncBanner = signal<string | null>(null);

  private readonly companyDisplayMap = new Map<string, string>(
    TRACKED_TRANSCRIPT_COMPANIES.map(c => [c.symbol.toUpperCase(), c.displayName])
  );

  companyCounts = computed(() => {
    const counts = new Map<string, number>();
    for (const item of this.allTranscripts()) {
      const sym = (item.symbol || '').toUpperCase();
      counts.set(sym, (counts.get(sym) ?? 0) + 1);
    }
    return counts;
  });

  filteredTranscripts = computed(() => {
    const active = this.selectedSymbol();
    const list = this.allTranscripts();
    if (active === 'ALL') {
      return list;
    }
    return list.filter(t => (t.symbol || '').toUpperCase() === active);
  });

  groupedTranscripts = computed<TranscriptDateGroup[]>(() => {
    const items = this.filteredTranscripts();
    const groups = new Map<string, TranscriptDateGroup>();

    for (const item of items) {
      const { dateKey, dateHeader } = this.formatDateGroup(item.broadcastDateTime);
      let group = groups.get(dateKey);
      if (!group) {
        group = { dateKey, dateHeader, items: [] };
        groups.set(dateKey, group);
      }
      group.items.push(item);
    }

    return Array.from(groups.values());
  });

  ngOnInit(): void {
    this.loadTranscripts();
  }

  loadTranscripts(): void {
    this.isLoading.set(true);
    this.errorMessage.set(null);

    const symbols = this.trackedCompanies.map(c => c.symbol);
    this.transcriptService.getTranscriptsForSymbols(symbols).subscribe({
      next: (items) => {
        this.allTranscripts.set(items);
        this.isLoading.set(false);
      },
      error: () => {
        this.errorMessage.set('Unable to load earnings call transcripts from the server.');
        this.isLoading.set(false);
      }
    });
  }

  syncAllCompanies(): void {
    if (this.isSyncing()) return;

    this.isSyncing.set(true);
    this.syncBanner.set(null);
    this.errorMessage.set(null);

    const symbols = this.trackedCompanies.map(c => c.symbol);
    this.transcriptService.syncTranscripts(symbols, 6).subscribe({
      next: (res) => {
        const newlySaved = (res?.results ?? []).reduce((acc, r) => acc + (r.newlySaved || 0), 0);
        this.syncBanner.set(
          newlySaved > 0
            ? `Synced ${res.syncedSymbols} companies (${newlySaved} new transcript${newlySaved === 1 ? '' : 's'} added).`
            : `Synced ${res.syncedSymbols} companies. Everything is up to date.`
        );
        this.isSyncing.set(false);
        this.loadTranscripts();
      },
      error: () => {
        this.errorMessage.set('Failed to sync transcripts from NSE. Please try again.');
        this.isSyncing.set(false);
      }
    });
  }

  selectCompanyFilter(symbol: string): void {
    this.selectedSymbol.set(symbol);
  }

  getCompanyCount(symbol: string): number {
    return this.companyCounts().get(symbol.toUpperCase()) ?? 0;
  }

  getDisplayCompanyName(item: StockTranscriptItem): string {
    const raw = (item.companyName || '').trim();
    if (raw) return raw;
    return this.companyDisplayMap.get((item.symbol || '').toUpperCase()) ?? item.symbol;
  }

  getHeadline(item: StockTranscriptItem): string {
    const subject = (item.subject || '').trim();
    if (subject) return subject;
    if (item.quarterLabel) {
      return `Earnings Call Transcript - ${item.quarterLabel}`;
    }
    return 'Announcement under Regulation 30 (LODR)-Earnings Call Transcript';
  }

  private formatDateGroup(dateStr?: string | null): { dateKey: string; dateHeader: string } {
    if (!dateStr) {
      return { dateKey: 'UNKNOWN', dateHeader: 'EARLIER' };
    }

    const parsed = new Date(dateStr);
    if (Number.isNaN(parsed.getTime())) {
      return { dateKey: 'UNKNOWN', dateHeader: 'EARLIER' };
    }

    const day = parsed.getDate();
    const month = parsed.toLocaleString('en-US', { month: 'long' }).toUpperCase();
    const year = parsed.getFullYear();

    const yyyy = year;
    const mm = String(parsed.getMonth() + 1).padStart(2, '0');
    const dd = String(day).padStart(2, '0');

    return {
      dateKey: `${yyyy}-${mm}-${dd}`,
      dateHeader: `${day} ${month} ${year}`
    };
  }
}
