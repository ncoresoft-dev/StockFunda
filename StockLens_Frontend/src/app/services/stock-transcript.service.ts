import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, forkJoin, of } from 'rxjs';
import { catchError, map } from 'rxjs/operators';
import { environment } from '../../environments/environment';
import {
  StockTranscriptItem,
  StockTranscriptListResponse,
  StockTranscriptSyncResponse
} from '../models/stock-transcript.model';

@Injectable({
  providedIn: 'root'
})
export class StockTranscriptService {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = `${environment.apiUrl}/api/transcripts`;

  getTranscriptsBySymbol(symbol: string): Observable<StockTranscriptListResponse> {
    const params = new HttpParams().set('ticker', symbol.trim().toUpperCase());
    return this.http.get<StockTranscriptListResponse>(this.apiUrl, { params });
  }

  getTranscriptsForSymbols(symbols: string[]): Observable<StockTranscriptItem[]> {
    const cleanSymbols = symbols
      .map(s => s.trim().toUpperCase())
      .filter((s, idx, arr) => s.length > 0 && arr.indexOf(s) === idx);

    if (cleanSymbols.length === 0) {
      return of([]);
    }

    const requests = cleanSymbols.map(symbol =>
      this.getTranscriptsBySymbol(symbol).pipe(
        map(res => res?.transcripts ?? []),
        catchError(() => of([] as StockTranscriptItem[]))
      )
    );

    return forkJoin(requests).pipe(
      map(lists =>
        lists
          .flat()
          .sort((a, b) => {
            const ta = a.broadcastDateTime ? new Date(a.broadcastDateTime).getTime() : 0;
            const tb = b.broadcastDateTime ? new Date(b.broadcastDateTime).getTime() : 0;
            return tb - ta;
          })
      )
    );
  }

  syncTranscripts(symbols: string[], months = 6): Observable<StockTranscriptSyncResponse> {
    const params = new HttpParams()
      .set('symbols', symbols.map(s => s.trim().toUpperCase()).join(','))
      .set('months', String(months));

    return this.http.post<StockTranscriptSyncResponse>(`${this.apiUrl}/sync`, null, { params });
  }
}
