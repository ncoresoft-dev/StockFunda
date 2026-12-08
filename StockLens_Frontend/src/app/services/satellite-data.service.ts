import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, of } from 'rxjs';
import { catchError, map, shareReplay, timeout } from 'rxjs/operators';
import { environment } from '../../environments/environment';
import {
  IndustrialSite,
  SatelliteImage,
  MonthlyNo2Series,
  FurnaceHeatSeries,
  SatelliteDetectionResponse,
  SatelliteSyncStatus,
  PortMaritimeTraffic
} from '../models/satellite-activity.model';

/**
 * 15-minute timeout for Copernicus cold-sync / NO2 series requests.
 */
export const SATELLITE_CHART_TIMEOUT_MS = 15 * 60 * 1000;

@Injectable({
  providedIn: 'root'
})
export class SatelliteDataService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.apiUrl;
  private mapboxToken$?: Observable<string>;

  getMapboxToken(): Observable<string> {
    if (!this.mapboxToken$) {
      const fallback = environment.mapboxToken?.trim() || '';
      this.mapboxToken$ = this.http
        .get<{ mapboxToken?: string }>(`${this.baseUrl}/api/satellite/config`)
        .pipe(
          map(res => res?.mapboxToken?.trim() || fallback),
          catchError(() => of(fallback)),
          shareReplay(1)
        );
    }
    return this.mapboxToken$;
  }

  getSites(sector?: string): Observable<IndustrialSite[]> {
    let params = new HttpParams();
    if (sector && sector.trim().length > 0 && sector !== 'All') {
      params = params.set('sector', sector.trim());
    }
    return this.http.get<IndustrialSite[]>(`${this.baseUrl}/api/satellite/sites`, { params });
  }

  getImage(siteId?: string, refresh: boolean = false): Observable<SatelliteImage> {
    let params = new HttpParams().set('refresh', refresh.toString());
    if (siteId && siteId.trim().length > 0) {
      params = params.set('siteId', siteId.trim());
    }
    return this.http.get<SatelliteImage>(`${this.baseUrl}/api/satellite/image`, { params });
  }

  getNo2Series(siteId?: string, months: number = 24, refresh: boolean = false): Observable<MonthlyNo2Series> {
    let params = new HttpParams()
      .set('months', months.toString())
      .set('refresh', refresh.toString());
    if (siteId && siteId.trim().length > 0) {
      params = params.set('siteId', siteId.trim());
    }
    return this.http
      .get<MonthlyNo2Series>(`${this.baseUrl}/api/satellite/no2-series`, { params })
      .pipe(timeout(SATELLITE_CHART_TIMEOUT_MS));
  }

  getFurnaceHeatSeries(siteId?: string, refresh: boolean = false): Observable<FurnaceHeatSeries> {
    let params = new HttpParams().set('refresh', refresh.toString());
    if (siteId && siteId.trim().length > 0) {
      params = params.set('siteId', siteId.trim());
    }
    return this.http
      .get<FurnaceHeatSeries>(`${this.baseUrl}/api/satellite/furnace-heat-series`, { params })
      .pipe(timeout(SATELLITE_CHART_TIMEOUT_MS));
  }

  startSiteSync(siteId: string, refresh: boolean = false): Observable<SatelliteSyncStatus> {
    const params = new HttpParams().set('refresh', refresh.toString());
    return this.http.post<SatelliteSyncStatus>(
      `${this.baseUrl}/api/satellite/sites/${encodeURIComponent(siteId)}/sync`,
      {},
      { params }
    );
  }

  getSyncStatus(siteId: string): Observable<SatelliteSyncStatus> {
    const params = new HttpParams().set('siteId', siteId.trim());
    return this.http.get<SatelliteSyncStatus>(`${this.baseUrl}/api/satellite/sync-status`, { params });
  }

  getDetection(siteId?: string, refresh: boolean = false): Observable<SatelliteDetectionResponse> {
    let params = new HttpParams().set('refresh', refresh.toString());
    if (siteId && siteId.trim().length > 0) {
      params = params.set('siteId', siteId.trim());
    }
    return this.http.get<SatelliteDetectionResponse>(`${this.baseUrl}/api/satellite/detection`, { params });
  }

  getPortTraffic(siteId?: string, refresh: boolean = false): Observable<PortMaritimeTraffic> {
    let params = new HttpParams().set('refresh', refresh.toString());
    if (siteId && siteId.trim().length > 0) {
      params = params.set('siteId', siteId.trim());
    }
    return this.http.get<PortMaritimeTraffic>(`${this.baseUrl}/api/satellite/port-traffic`, { params });
  }
}
