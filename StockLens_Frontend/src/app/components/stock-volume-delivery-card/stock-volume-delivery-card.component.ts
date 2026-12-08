import { Component, Input, OnChanges, OnInit, SimpleChanges, computed, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { VolumeDeliveryAnalysisResponse } from '../../models/stock-volume-delivery.model';

export type DeliveryPeriodTab = 'Day' | 'Week' | '1 Month';

@Component({
  selector: 'app-stock-volume-delivery-card',
  standalone: true,
  imports: [CommonModule],
  templateUrl: './stock-volume-delivery-card.component.html',
  styleUrl: './stock-volume-delivery-card.component.css'
})
export class StockVolumeDeliveryCardComponent implements OnInit, OnChanges {
  @Input({ required: true }) symbol: string = 'RELIANCE';
  @Input() exchange: string = 'NSE';
  @Input() companyName: string = '';
  @Input() analysisData: VolumeDeliveryAnalysisResponse | null = null;
  @Input() isLightTheme: boolean = false;

  deliveryData = signal<VolumeDeliveryAnalysisResponse | null>(null);
  isLoading = computed(() => !this.deliveryData() && !this.errorMessage());
  errorMessage = signal<string | null>(null);
  activePeriod = signal<DeliveryPeriodTab>('Day');

  ngOnInit(): void {
    if (this.analysisData) {
      this.deliveryData.set(this.analysisData);
      this.errorMessage.set(null);
    }
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['analysisData']) {
      if (this.analysisData) {
        this.deliveryData.set(this.analysisData);
        this.errorMessage.set(null);
      } else if (changes['analysisData'].previousValue !== undefined) {
        this.deliveryData.set(null);
        this.errorMessage.set(`Volume and delivery breakdown is currently unavailable for ${this.companyName || this.symbol}.`);
      }
    }
    if (changes['symbol'] && changes['symbol'].currentValue !== changes['symbol'].previousValue && !changes['symbol'].firstChange) {
      this.deliveryData.set(null);
      this.errorMessage.set(null);
    }
  }

  getDisplayTitle(): string {
    const name = this.companyName || this.deliveryData()?.companyName || this.symbol;
    return `${name} Day VOLUME ANALYSIS`;
  }

  getMaxTradedVolume(): number {
    const d = this.deliveryData();
    if (!d) return 1;
    const v1 = d.day?.tradedVolume || 0;
    const v2 = d.week?.tradedVolume || 0;
    const v3 = d.month?.tradedVolume || 0;
    return Math.max(v1, v2, v3, 1);
  }

  getTradedBarHeightPct(tradedVol?: number): number {
    if (!tradedVol || tradedVol <= 0) return 60;
    const max = this.getMaxTradedVolume();
    const minHeight = 65;
    const ratio = Math.min(1, Math.max(0, tradedVol / max));
    return Math.round(minHeight + (100 - minHeight) * ratio);
  }

  getDayTradedVsWeekTrend(): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    const d = this.deliveryData();
    return this.computeTradedTrend(d?.day, d?.week, 'week avg');
  }

  getDayDeliveryVsWeekTrend(): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    const d = this.deliveryData();
    return this.computeDeliveryTrend(d?.day, d?.week, 'week avg');
  }

  getDayVsWeekTrend(): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    return this.getDayDeliveryVsWeekTrend();
  }

  getDayVsWeekPtsDiff(): { diff: number; text: string; isPositive: boolean } | null {
    const d = this.deliveryData();
    return this.computePtsDiff(d?.day, d?.week);
  }

  getWeekTradedVsMonthTrend(): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    const d = this.deliveryData();
    return this.computeTradedTrend(d?.week, d?.month, 'month avg');
  }

  getWeekDeliveryVsMonthTrend(): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    const d = this.deliveryData();
    return this.computeDeliveryTrend(d?.week, d?.month, 'month avg');
  }

  getWeekVsMonthTrend(): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    return this.getWeekDeliveryVsMonthTrend();
  }

  getWeekVsMonthPtsDiff(): { diff: number; text: string; isPositive: boolean } | null {
    const d = this.deliveryData();
    return this.computePtsDiff(d?.week, d?.month);
  }

  private computeTradedTrend(
    current: { tradedVolume: number; formattedTradedVolume?: string } | undefined,
    baseline: { tradedVolume: number; formattedTradedVolume?: string } | undefined,
    baselineLabel: string
  ): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    if (!current?.tradedVolume || !baseline?.tradedVolume) return null;
    if (baseline.tradedVolume <= 0 || current.tradedVolume <= 0) return null;

    return this.formatVolumeMultiplier(
      'Traded Volume',
      current.tradedVolume,
      baseline.tradedVolume,
      current.formattedTradedVolume || this.formatVolume(current.tradedVolume),
      baseline.formattedTradedVolume || this.formatVolume(baseline.tradedVolume),
      baselineLabel
    );
  }

  private computeDeliveryTrend(
    current: { tradedVolume: number; deliveryPercentage: number; deliveryVolume?: number; formattedDeliveryVolume?: string } | undefined,
    baseline: { tradedVolume: number; deliveryPercentage: number; deliveryVolume?: number; formattedDeliveryVolume?: string } | undefined,
    baselineLabel: string
  ): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } | null {
    if (!current || !baseline) return null;

    const currentVol = current.deliveryVolume || (current.tradedVolume * (current.deliveryPercentage / 100));
    const baselineVol = baseline.deliveryVolume || (baseline.tradedVolume * (baseline.deliveryPercentage / 100));
    if (!currentVol || !baselineVol || baselineVol <= 0 || currentVol <= 0) return null;

    return this.formatVolumeMultiplier(
      'Delivery Volume',
      currentVol,
      baselineVol,
      current.formattedDeliveryVolume || this.formatVolume(currentVol),
      baseline.formattedDeliveryVolume || this.formatVolume(baselineVol),
      baselineLabel
    );
  }

  private formatVolumeMultiplier(
    label: string,
    currentVol: number,
    baselineVol: number,
    currentFmt: string,
    baselineFmt: string,
    baselineLabel: string
  ): { multiplier: number; isHigher: boolean; multiplierText: string; tooltip: string } {
    const isHigher = currentVol >= baselineVol;
    const mult = isHigher ? (currentVol / baselineVol) : (baselineVol / currentVol);
    const multStr = mult.toFixed(2) + 'x';
    const arrow = isHigher ? '▲' : '▼';
    const tag = isHigher ? 'higher' : 'lower';

    return {
      multiplier: +mult.toFixed(2),
      isHigher,
      multiplierText: `${arrow} ${multStr}`,
      tooltip: `${label}: ${arrow} ${multStr} ${tag} vs ${baselineLabel} (${currentFmt} vs ${baselineFmt})`
    };
  }

  private computePtsDiff(
    current: { deliveryPercentage?: number | null } | undefined,
    baseline: { deliveryPercentage?: number | null } | undefined
  ): { diff: number; text: string; isPositive: boolean } | null {
    if (current?.deliveryPercentage === undefined || current?.deliveryPercentage === null ||
      baseline?.deliveryPercentage === undefined || baseline?.deliveryPercentage === null) {
      return null;
    }
    // If neither period reported real delivery percentage, do not display a misleading 0.00% badge
    if (current.deliveryPercentage <= 0 && baseline.deliveryPercentage <= 0) {
      return null;
    }

    const diff = +(current.deliveryPercentage - baseline.deliveryPercentage).toFixed(2);
    const sign = diff > 0 ? '+' : '';
    return {
      diff,
      text: `${sign}${diff.toFixed(2)}%`,
      isPositive: diff >= 0
    };
  }

  loadDeliveryData(): void {
    if (!this.symbol) return;

    if (this.analysisData) {
      this.deliveryData.set(this.analysisData);
      this.errorMessage.set(null);
    }
  }

  formatVolume(val?: number): string {
    if (val === null || val === undefined || isNaN(val)) return '0';
    if (val >= 10000000) {
      return (val / 1000000).toFixed(2) + 'M';
    }
    if (val >= 1000000) {
      return (val / 1000000).toFixed(2) + 'M';
    }
    if (val >= 1000) {
      return (val / 1000).toFixed(1) + 'K';
    }
    return val.toLocaleString();
  }
}
