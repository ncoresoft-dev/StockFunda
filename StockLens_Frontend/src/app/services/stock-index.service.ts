import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, of } from 'rxjs';
import { catchError, map, tap, shareReplay } from 'rxjs/operators';
import { environment } from '../../environments/environment';
import { Nifty50StockItem, IndexAttributionResponse } from '../models/stock-index.model';

@Injectable({
  providedIn: 'root'
})
export class StockIndexService {
  private http = inject(HttpClient);
  private apiUrl = `${environment.apiUrl}/api/v1/indices`;
  
  // Cache to avoid hitting API constantly on tab switches
  private cachedNifty50List: Nifty50StockItem[] | null = null;
  private inFlightNifty50$: Observable<Nifty50StockItem[]> | null = null;
  private cachedSensexList: Nifty50StockItem[] | null = null;
  private inFlightSensex$: Observable<Nifty50StockItem[]> | null = null;
  private cachedBankNiftyList: Nifty50StockItem[] | null = null;
  private inFlightBankNifty$: Observable<Nifty50StockItem[]> | null = null;
  private inFlightSymbolsMap = new Map<string, Observable<Nifty50StockItem[]>>();

  /**
   * Returns NIFTY 50 constituent companies for the UI
   */
  getNifty50List(forceRefresh = false): Observable<Nifty50StockItem[]> {
    return this.fetchIndexList({
      endpoint: 'nifty-50',
      exchange: 'NSE',
      enrichFromNifty50: false,
      errorLabel: 'Nifty 50',
      getCached: () => this.cachedNifty50List,
      setCached: (data) => { this.cachedNifty50List = data; },
      getInFlight: () => this.inFlightNifty50$,
      setInFlight: (obs) => { this.inFlightNifty50$ = obs; }
    }, forceRefresh);
  }

  /**
   * Returns BSE SENSEX constituent companies for the UI
   */
  getSensexList(forceRefresh = false): Observable<Nifty50StockItem[]> {
    return this.fetchIndexList({
      endpoint: 'sensex',
      defaultSector: 'Equities',
      exchange: 'BSE',
      enrichFromNifty50: true,
      errorLabel: 'BSE Sensex',
      getCached: () => this.cachedSensexList,
      setCached: (data) => { this.cachedSensexList = data; },
      getInFlight: () => this.inFlightSensex$,
      setInFlight: (obs) => { this.inFlightSensex$ = obs; }
    }, forceRefresh);
  }

  /**
   * Returns NIFTY BANK constituent companies for the UI
   */
  getBankNiftyList(forceRefresh = false): Observable<Nifty50StockItem[]> {
    return this.fetchIndexList({
      endpoint: 'bank-nifty',
      defaultSector: 'Financial Services',
      exchange: 'NSE',
      enrichFromNifty50: true,
      errorLabel: 'Bank Nifty',
      getCached: () => this.cachedBankNiftyList,
      setCached: (data) => { this.cachedBankNiftyList = data; },
      getInFlight: () => this.inFlightBankNifty$,
      setInFlight: (obs) => { this.inFlightBankNifty$ = obs; }
    }, forceRefresh);
  }

  private fetchIndexList(
    config: {
      endpoint: string;
      defaultSector?: string;
      exchange: 'NSE' | 'BSE';
      enrichFromNifty50: boolean;
      errorLabel: string;
      getCached: () => Nifty50StockItem[] | null;
      setCached: (data: Nifty50StockItem[]) => void;
      getInFlight: () => Observable<Nifty50StockItem[]> | null;
      setInFlight: (obs: Observable<Nifty50StockItem[]> | null) => void;
    },
    forceRefresh: boolean
  ): Observable<Nifty50StockItem[]> {
    const cached = config.getCached();
    if (!forceRefresh && cached && cached.length > 0) {
      return of(cached);
    }

    const inFlight = config.getInFlight();
    if (!forceRefresh && inFlight) {
      return inFlight;
    }

    const request$ = this.http.get<any[]>(`${this.apiUrl}/${config.endpoint}`).pipe(
      map(data => {
        const mapped = (data || []).map(item => this.mapToStockItem(item, config.exchange, config.defaultSector));

        if (config.enrichFromNifty50 && this.cachedNifty50List && this.cachedNifty50List.length > 0) {
          const niftyMap = new Map(this.cachedNifty50List.map(s => [s.symbol.toUpperCase(), s]));
          mapped.forEach(s => {
            const nStock = niftyMap.get(s.symbol.toUpperCase());
            if (nStock) {
              if (s.price == null && nStock.price != null) s.price = nStock.price;
              if (s.marketCap == null && nStock.marketCap != null) s.marketCap = nStock.marketCap;
              if (!s.logoUrl && nStock.logoUrl) s.logoUrl = nStock.logoUrl;
            }
          });
        }

        this.computeWeightages(mapped);
        return mapped;
      }),
      tap(mappedData => {
        config.setCached(mappedData);
        config.setInFlight(null);
      }),
      catchError(error => {
        console.error(`Error fetching ${config.errorLabel} companies:`, error);
        config.setInFlight(null);
        return of(config.getCached() || []);
      }),
      shareReplay(1)
    );

    config.setInFlight(request$);
    return request$;
  }

  private mapToStockItem(item: any, exchange: string, defaultSector?: string): Nifty50StockItem {
    return {
      symbol: item.symbol,
      companyName: item.companyName || item.company_name,
      sector: defaultSector ? (item.sector || defaultSector) : item.sector,
      logoUrl: item.logoUrl || item.logo_url,
      websiteUrl: item.websiteUrl || item.website_url,
      price: item.price,
      marketCap: item.marketCap ?? item.market_cap,
      profitGrowthYoy: item.profitGrowthYoy ?? item.profit_growth_yoy,
      weightagePercentage: item.weightagePercentage ?? item.weightage_percentage,
      exchange
    } as Nifty50StockItem;
  }

  private computeWeightages(mapped: Nifty50StockItem[]): void {
    const totalCap = mapped.reduce((sum, s) => sum + (s.marketCap || 0), 0);
    if (totalCap > 0) {
      mapped.forEach(s => {
        if (s.weightagePercentage === undefined && s.marketCap) {
          s.weightagePercentage = Math.round((s.marketCap / totalCap) * 10000) / 100;
        }
      });
    }
  }

  /**
   * Updates price and market cap for a symbol in local cache
   */
  updateStockInCache(symbol: string, price?: number | null, marketCap?: number | null): void {
    if (!symbol) return;
    const cleanSym = symbol.trim().toUpperCase();

    const updateItem = (item?: Nifty50StockItem) => {
      if (item) {
        if (price !== undefined && price !== null && price > 0) {
          item.price = price;
        }
        if (marketCap !== undefined && marketCap !== null && marketCap > 0) {
          item.marketCap = marketCap;
        }
      }
    };

    if (this.cachedNifty50List) {
      updateItem(this.cachedNifty50List.find(s => s.symbol?.toUpperCase() === cleanSym));
    }
    if (this.cachedSensexList) {
      updateItem(this.cachedSensexList.find(s => s.symbol?.toUpperCase() === cleanSym));
    }
    if (this.cachedBankNiftyList) {
      updateItem(this.cachedBankNiftyList.find(s => s.symbol?.toUpperCase() === cleanSym));
    }
  }

  /**
   * Clears in-memory cache so next call always hits API
   */
  clearCache(): void {
    this.cachedNifty50List = null;
    this.inFlightNifty50$ = null;
    this.cachedSensexList = null;
    this.inFlightSensex$ = null;
    this.cachedBankNiftyList = null;
    this.inFlightBankNifty$ = null;
    this.inFlightSymbolsMap.clear();
  }

  /**
   * Retrieves a cached stock item if present across Nifty 50, Sensex, or Bank Nifty
   */
  getCachedStockBySymbol(symbol: string): Nifty50StockItem | undefined {
    if (!symbol) return undefined;
    const clean = symbol.trim().toUpperCase();
    return (
      this.cachedNifty50List?.find(s => s.symbol.toUpperCase() === clean) ||
      this.cachedSensexList?.find(s => s.symbol.toUpperCase() === clean) ||
      this.cachedBankNiftyList?.find(s => s.symbol.toUpperCase() === clean)
    );
  }

  /**
   * Finds stock items matching a list of symbols (for Watchlist tab or custom queries).
   * Queries the dedicated backend endpoint so non-Nifty stocks (e.g. BANDHANBNK) return real logo, CMP, and market cap.
   */
  getStocksBySymbols(symbols: string[]): Observable<Nifty50StockItem[]> {
    if (!symbols || symbols.length === 0) {
      return of([]);
    }

    const cleanSymbols = Array.from(new Set(symbols.map(s => s.trim().toUpperCase()))).filter(Boolean).sort();
    const joined = cleanSymbols.join(',');

    if (this.inFlightSymbolsMap.has(joined)) {
      return this.inFlightSymbolsMap.get(joined)!;
    }

    const obs$ = this.http.get<any[]>(`${this.apiUrl}/stocks-by-symbols?symbols=${encodeURIComponent(joined)}`).pipe(
      map(data => data.map(item => ({
        symbol: item.symbol,
        companyName: item.companyName || item.company_name,
        sector: item.sector || 'Equities',
        logoUrl: item.logoUrl || item.logo_url,
        websiteUrl: item.websiteUrl || item.website_url,
        price: item.price,
        marketCap: item.marketCap ?? item.market_cap,
        change: item.change,
        changePercent: item.changePercent ?? item.change_percent,
        isPositive: item.isPositive ?? item.is_positive ?? (item.change_percent != null ? item.change_percent >= 0 : (item.change != null ? item.change >= 0 : true)),
        trendPath: item.trendPath || item.trend_path,
        sevenDayPrices: item.sevenDayPrices || item.seven_day_prices,
        exchange: 'NSE'
      } as Nifty50StockItem))),
      tap(() => {
        this.inFlightSymbolsMap.delete(joined);
      }),
      catchError(error => {
        console.warn('Error fetching stocks by symbols from API, falling back to cache:', error);
        this.inFlightSymbolsMap.delete(joined);
        if (this.cachedNifty50List) {
          return of(this.cachedNifty50List.filter(s => cleanSymbols.includes(s.symbol?.toUpperCase())));
        }
        return of([]);
      }),
      shareReplay(1)
    );

    this.inFlightSymbolsMap.set(joined, obs$);
    return obs$;
  }

  private attributionCache = new Map<string, IndexAttributionResponse>();

  /**
   * Retrieves index attribution analytics (Who Moved NIFTY, Tug of War, Donut Slices, Contributors)
   */
  getIndexAttribution(indexKey: string, forceRefresh = false): Observable<IndexAttributionResponse | null> {
    const cleanKey = (indexKey || 'nifty-50').trim().toLowerCase();

    if (!forceRefresh && this.attributionCache.has(cleanKey)) {
      return of(this.attributionCache.get(cleanKey)!);
    }

    const url = `${this.apiUrl}/attribution/${encodeURIComponent(cleanKey)}${forceRefresh ? '?forceRefresh=true' : ''}`;
    return this.http.get<IndexAttributionResponse>(url).pipe(
      tap(data => {
        if (data) {
          this.attributionCache.set(cleanKey, data);
        }
      }),
      catchError(err => {
        console.warn(`Could not fetch index attribution for ${cleanKey}:`, err);
        return of(this.attributionCache.get(cleanKey) || null);
      })
    );
  }
}

