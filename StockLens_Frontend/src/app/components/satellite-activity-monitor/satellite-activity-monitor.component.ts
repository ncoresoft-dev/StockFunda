import { Component, OnInit, AfterViewInit, OnDestroy, NgZone, inject, signal, computed } from '@angular/core';
import { Subject, Subscription, of } from 'rxjs';
import { catchError, map, switchMap } from 'rxjs/operators';
import { CommonModule } from '@angular/common';
import { RouterModule, ActivatedRoute, Router } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { HighchartsChartComponent } from 'highcharts-angular';
import * as Highcharts from 'highcharts';
import 'highcharts/highcharts-more';
import { HeaderComponent } from '../header/header.component';
import { SatelliteDataService } from '../../services/satellite-data.service';
import { environment } from '../../../environments/environment';
import {
  IndustrialSite,
  SatelliteImage,
  MonthlyNo2Series,
  FurnaceHeatSeries,
  SatelliteSyncStatus,
  DetectedFacilityObject,
  SatelliteDetectionResponse,
  PortMaritimeTraffic,
  PortVessel
} from '../../models/satellite-activity.model';

declare var mapboxgl: any;

@Component({
  selector: 'app-satellite-activity-monitor',
  standalone: true,
  imports: [
    CommonModule,
    RouterModule,
    FormsModule,
    HighchartsChartComponent,
    HeaderComponent
  ],
  templateUrl: './satellite-activity-monitor.component.html',
  styleUrls: ['./satellite-activity-monitor.component.css']
})
export class SatelliteActivityMonitorComponent implements OnInit, AfterViewInit, OnDestroy {
  private readonly satelliteService = inject(SatelliteDataService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly ngZone = inject(NgZone);

  readonly Math = Math;

  // Highcharts bindings
  Highcharts: typeof Highcharts = Highcharts;
  chartOptions: Highcharts.Options = {};
  updateChartFlag = false;
  heatChartOptions: Highcharts.Options = {};
  updateHeatChartFlag = false;

  private readonly emptySite: IndustrialSite = {
    id: '',
    name: '',
    companySymbol: '',
    sector: '',
    secondarySignal: 'None',
    description: '',
    boundingBox: [],
    imageDaysBack: 90,
    maxCloudCoverage: 20
  };

  // State signals
  sites = signal<IndustrialSite[]>([]);
  selectedSector = signal<string>('All');
  availableSectors = computed<string[]>(() => {
    const sectors = Array.from(new Set(this.sites().map(s => s.sector || 'Oil & Gas')));
    return ['All', ...sectors];
  });
  filteredSites = computed<IndustrialSite[]>(() => {
    const sec = this.selectedSector();
    if (sec === 'All') return this.sites();
    return this.sites().filter(s => (s.sector || 'Oil & Gas') === sec);
  });
  selectedSiteId = signal<string>('ioc-panipat');
  selectedSite = computed<IndustrialSite>(() => {
    const list = this.sites();
    const id = this.selectedSiteId();
    return list.find(s => s.id === id || s.companySymbol.toLowerCase() === id.toLowerCase()) || list[0] || this.emptySite;
  });
  isOilGasSite = computed<boolean>(() => {
    const sec = (this.selectedSite().sector || 'Oil & Gas').trim().toLowerCase();
    return sec === 'oil & gas';
  });
  isSteelSite = computed<boolean>(() => {
    const sec = (this.selectedSite().sector || this.no2Series()?.sector || '').toLowerCase();
    return sec.includes('steel') || sec.includes('metal');
  });
  hasFurnaceHeat = computed<boolean>(() =>
    (this.selectedSite().secondarySignal || 'None').trim().toLowerCase() === 'furnaceheat'
  );
  isPortSite = computed<boolean>(() => {
    const site = this.selectedSite();
    const sec = (site.sector || '').trim().toLowerCase();
    return sec.includes('port') || site.id === 'adaniports-mundra' || !!site.portCode;
  });
  activeSignalTab = signal<'no2' | 'furnaceHeat'>('no2');

  // Maritime Port Traffic (ShipFinder AIS for Port Sites)
  portTraffic = signal<PortMaritimeTraffic | null>(null);
  portTrafficState = signal<'idle' | 'loading' | 'ready' | 'error'>('idle');
  portTrafficError = signal<string | null>(null);
  activePortTab = signal<'inbound' | 'passing' | 'berthed' | 'anchored'>('inbound');
  portVesselSearch = signal<string>('');

  filteredPortVessels = computed<PortVessel[]>(() => {
    const traffic = this.portTraffic();
    if (!traffic) return [];
    const tab = this.activePortTab();
    const source =
      tab === 'inbound' ? traffic.expectedArrivals :
        tab === 'passing' ? traffic.passingVessels :
          tab === 'berthed' ? traffic.berthedVessels :
            traffic.anchoredVessels;
    const q = this.portVesselSearch().trim().toLowerCase();
    if (!q) return source ?? [];
    return (source ?? []).filter(v =>
      (v.shipName || '').toLowerCase().includes(q) ||
      (v.mmsi || '').toLowerCase().includes(q) ||
      (v.imo || '').toLowerCase().includes(q) ||
      (v.shipType || '').toLowerCase().includes(q) ||
      (v.destination || '').toLowerCase().includes(q) ||
      (v.flag || '').toLowerCase().includes(q)
    );
  });

  utilizationChartOptions: Highcharts.Options = {};
  updateUtilizationChartFlag = false;
  hasUtilizationData = signal<boolean>(false);
  hasRevenueOverlay = signal<boolean>(false);

  satelliteImage = signal<SatelliteImage | null>(null);
  no2Series = signal<MonthlyNo2Series | null>(null);
  heatSeries = signal<FurnaceHeatSeries | null>(null);
  syncStatus = signal<SatelliteSyncStatus | null>(null);

  isImageLoading = signal<boolean>(false);
  isLoading = computed<boolean>(() => this.isImageLoading());
  isRefreshing = signal<boolean>(false);
  chartState = signal<'idle' | 'loading' | 'ready' | 'empty' | 'error'>('idle');
  chartError = signal<string | null>(null);
  chartElapsedSeconds = signal<number>(0);
  heatState = signal<'idle' | 'loading' | 'ready' | 'empty' | 'error'>('idle');
  heatError = signal<string | null>(null);
  heatElapsedSeconds = signal<number>(0);
  errorMessage = signal<string | null>(null);
  errorType = signal<'credentials' | 'ratelimit' | 'network' | 'general' | null>(null);

  readonly chartDisplayMonths = 12;

  // Table filter (default to valid readings only)
  tableFilter = signal<'all' | 'validOnly'>('validOnly');

  filteredPoints = computed(() => {
    const series = this.no2Series();
    if (!series || !series.points) return [];
    if (this.tableFilter() === 'validOnly') {
      return series.points.filter(p => p.hasValidData && p.siteSignalMicromol !== null && p.siteSignalMicromol !== undefined);
    }
    return series.points;
  });

  filteredHeatPoints = computed(() => {
    return this.heatSeries()?.points ?? [];
  });

  // Modal preview for satellite image
  isImageModalOpen = signal<boolean>(false);
  isMethodologyOpen = signal<boolean>(false);

  // View mode: interactive live Mapbox GL JS map vs static snapshot
  viewMode = signal<'interactive' | 'static'>('interactive');
  private cardMap: any = null;
  private modalMap: any = null;
  private mapboxToken: string = environment.mapboxToken?.trim() || '';

  // Facility Structure Detection (Storage Tanks Only)
  detection = signal<SatelliteDetectionResponse | null>(null);
  isDetecting = signal<boolean>(false);
  showDetections = signal<boolean>(true);
  selectedDetectedObject = signal<DetectedFacilityObject | null>(null);

  filteredDetectedObjects = computed(() => {
    const det = this.detection();
    if (!det || !det.objects) return [];
    return det.objects.filter(o => o.category === 'tank');
  });

  private hasInitialized = false;
  private readonly imageLoad$ = new Subject<{ siteId: string; refresh: boolean }>();
  private readonly detectionLoad$ = new Subject<{ siteId: string; refresh: boolean }>();
  private readonly chartLoad$ = new Subject<{ siteId: string; refresh: boolean }>();
  private readonly heatLoad$ = new Subject<{ siteId: string; refresh: boolean }>();
  private readonly portTrafficLoad$ = new Subject<{ siteId: string; refresh: boolean }>();
  private streamSubs = new Subscription();
  private syncPollTimer: ReturnType<typeof setInterval> | null = null;
  private heatPollTimer: ReturnType<typeof setTimeout> | null = null;
  private chartElapsedTimer: ReturnType<typeof setInterval> | null = null;
  private heatElapsedTimer: ReturnType<typeof setInterval> | null = null;

  constructor() {
    this.setupStreams();
  }

  private setupStreams(): void {
    // 1. Independent Mapbox satellite image stream (cancels stale in-flight fetch on site switch)
    this.streamSubs.add(
      this.imageLoad$
        .pipe(
          switchMap(req =>
            this.satelliteService.getImage(req.siteId, req.refresh).pipe(
              map(image => ({ req, image, error: null as any })),
              catchError(error => of({ req, image: null as SatelliteImage | null, error }))
            )
          )
        )
        .subscribe(({ req, image, error }) => {
          if (!this.isCurrentSiteMatch(req.siteId, image?.siteId)) {
            return;
          }
          this.isImageLoading.set(false);
          this.updateRefreshingFlag();

          if (error) {
            this.handleError(error);
            return;
          }

          if (image) {
            this.satelliteImage.set(image);
          }

          if (this.viewMode() === 'interactive') {
            setTimeout(() => {
              this.initCardMap();
              if (this.cardMap) {
                this.updateMapboxDetections(this.cardMap);
              }
            }, 80);
          }
        })
    );

    // 2. Independent AI Tank detection stream (cancels stale detection on site switch)
    this.streamSubs.add(
      this.detectionLoad$
        .pipe(
          switchMap(req =>
            this.satelliteService.getDetection(req.siteId, req.refresh).pipe(
              map(det => ({ req, det, error: null as any })),
              catchError(error => of({ req, det: null as SatelliteDetectionResponse | null, error }))
            )
          )
        )
        .subscribe(({ req, det, error }) => {
          if (!this.isCurrentSiteMatch(req.siteId, det?.siteId)) {
            return;
          }
          this.isDetecting.set(false);
          if (error) {
            console.warn('Facility detection service error:', error);
            return;
          }
          if (det) {
            this.detection.set(det);
            if (this.cardMap) this.updateMapboxDetections(this.cardMap);
            if (this.modalMap) this.updateMapboxDetections(this.modalMap);
          }
        })
    );

    // 3. Independent NO2 Trend chart stream (15m timeout, switchMap cancellation, explicit loading/empty/error states)
    this.streamSubs.add(
      this.chartLoad$
        .pipe(
          switchMap(req =>
            this.satelliteService.getNo2Series(req.siteId, 24, req.refresh).pipe(
              map(series => ({ req, series, error: null as any })),
              catchError(error => of({ req, series: null as MonthlyNo2Series | null, error }))
            )
          )
        )
        .subscribe(({ req, series, error }) => {
          if (!this.isCurrentSiteMatch(req.siteId, series?.siteId, series?.companySymbol)) {
            return;
          }

          this.stopChartElapsedTimer();
          this.updateRefreshingFlag();

          if (error) {
            this.no2Series.set(null);
            this.syncStatus.set(null);
            this.chartOptions = {};
            this.chartError.set(this.formatChartError(error));
            this.chartState.set('error');
            return;
          }

          this.no2Series.set(series);
          this.syncStatus.set(series?.syncStatus ?? null);

          if (series?.syncStatus?.state === 'Syncing') {
            this.startSyncPolling(series.siteId);
          }

          if (!series || !series.points || series.points.length === 0) {
            this.chartOptions = {};
            this.chartState.set('empty');
            return;
          }

          this.buildNo2Chart(series);
          this.chartState.set('ready');
        })
    );

    // 4. Independent Furnace Heat secondary signal stream (Sentinel-2 B12 hot pixels, 15m timeout, switchMap)
    this.streamSubs.add(
      this.heatLoad$
        .pipe(
          switchMap(req =>
            this.satelliteService.getFurnaceHeatSeries(req.siteId, req.refresh).pipe(
              map(series => ({ req, series, error: null as any })),
              catchError(error => of({ req, series: null as FurnaceHeatSeries | null, error }))
            )
          )
        )
        .subscribe(({ req, series, error }) => {
          if (!this.isCurrentSiteMatch(req.siteId, series?.siteId, series?.companySymbol)) {
            return;
          }

          this.updateRefreshingFlag();

          if (error) {
            this.stopHeatElapsedTimer();
            this.stopHeatPolling();
            this.heatSeries.set(null);
            this.heatChartOptions = {};
            this.heatError.set(this.formatChartError(error));
            this.heatState.set('error');
            return;
          }

          this.heatSeries.set(series);
          const st = series?.syncStatus;
          if (st && st.state === 'Syncing') {
            this.heatState.set('loading');
            this.scheduleHeatPoll(req.siteId);
            return;
          }

          if (st && st.state === 'Partial' && st.lastError) {
            this.stopHeatElapsedTimer();
            this.stopHeatPolling();
            this.heatChartOptions = {};
            this.heatError.set(st.lastError);
            this.heatState.set('error');
            return;
          }

          this.stopHeatElapsedTimer();
          this.stopHeatPolling();

          if (!series || !series.points || series.points.length === 0) {
            this.heatChartOptions = {};
            this.heatState.set('empty');
            return;
          }

          this.buildFurnaceHeatChart(series);
          this.heatState.set('ready');
        })
    );

    // 5. Independent ShipFinder Port Maritime Traffic stream (for Port Sites like Adani Mundra)
    this.streamSubs.add(
      this.portTrafficLoad$
        .pipe(
          switchMap(req =>
            this.satelliteService.getPortTraffic(req.siteId, req.refresh).pipe(
              map(traffic => ({ req, traffic, error: null as any })),
              catchError(error => of({ req, traffic: null as PortMaritimeTraffic | null, error }))
            )
          )
        )
        .subscribe(({ req, traffic, error }) => {
          if (!this.isCurrentSiteMatch(req.siteId, traffic?.siteId)) {
            return;
          }
          if (error) {
            this.portTraffic.set(null);
            this.portTrafficError.set(error?.error?.message || error?.message || 'Failed to load port maritime traffic.');
            this.portTrafficState.set('error');
            return;
          }
          this.portTraffic.set(traffic);
          if (traffic && !traffic.isConfigured) {
            this.portTrafficError.set(traffic.errorMessage || 'ShipFinder API key is not configured.');
            this.portTrafficState.set('ready');
            return;
          }
          if (traffic && traffic.errorMessage) {
            this.portTrafficError.set(traffic.errorMessage);
            this.portTrafficState.set('error');
            return;
          }
          this.portTrafficError.set(null);
          this.portTrafficState.set('ready');
        })
    );
  }

  private isCurrentSiteMatch(requestedSiteId: string, responseSiteId?: string | null, responseSymbol?: string | null): boolean {
    const active = this.selectedSite();
    const curId = this.selectedSiteId().trim().toLowerCase();
    const activeId = active.id.trim().toLowerCase();
    const activeSym = (active.companySymbol || '').trim().toLowerCase();
    const reqNorm = (requestedSiteId || '').trim().toLowerCase();

    const matchesRequest = reqNorm === curId || reqNorm === activeId || (activeSym !== '' && reqNorm === activeSym);
    if (!matchesRequest) {
      return false;
    }

    if (responseSiteId && responseSiteId.trim().length > 0) {
      const respNorm = responseSiteId.trim().toLowerCase();
      if (respNorm !== curId && respNorm !== activeId && respNorm !== activeSym) {
        return false;
      }
    }

    if (!responseSiteId && responseSymbol && responseSymbol.trim().length > 0 && activeSym !== '') {
      if (responseSymbol.trim().toLowerCase() !== activeSym) {
        return false;
      }
    }

    return true;
  }

  private updateRefreshingFlag(): void {
    if (!this.isImageLoading() && this.chartState() !== 'loading' && this.heatState() !== 'loading') {
      this.isRefreshing.set(false);
    }
  }

  ngOnInit(): void {
    this.streamSubs.add(
      this.satelliteService.getMapboxToken().subscribe(token => {
        if (token && token !== this.mapboxToken) {
          this.mapboxToken = token;
          if (this.viewMode() === 'interactive') {
            setTimeout(() => {
              if (!this.cardMap) this.initCardMap();
              if (this.isImageModalOpen() && !this.modalMap) this.initModalMap();
            }, 0);
          }
        }
      })
    );

    this.streamSubs.add(
      this.route.queryParams.subscribe(params => {
        const siteParam = params['site'] || params['symbol'] || 'reliance-jamnagar';
        if (!this.hasInitialized) {
          this.hasInitialized = true;
          this.selectedSiteId.set(siteParam);
          this.loadInitialData();
        } else {
          const current = this.selectedSite();
          const paramNorm = siteParam.trim().toLowerCase();
          const matchesCurrent =
            paramNorm === this.selectedSiteId().trim().toLowerCase() ||
            (current.companySymbol && paramNorm === current.companySymbol.trim().toLowerCase());
          if (!matchesCurrent) {
            this.selectedSiteId.set(siteParam);
            if (this.sites().length > 0 && this.selectedSite().id) {
              this.selectedSiteId.set(this.selectedSite().id);
            }
            this.resetSiteVisualState();
            this.fetchSiteActivity(false);
          }
        }
      })
    );
  }

  loadInitialData(): void {
    this.errorMessage.set(null);
    this.errorType.set(null);
    this.isImageLoading.set(true);
    this.prepareChartLoadingState();

    this.satelliteService.getSites().subscribe({
      next: (sitesList) => {
        if (sitesList && sitesList.length > 0) {
          this.sites.set(sitesList);
          // Reconcile selectedSiteId with the resolved site from sitesList so UI, API requests,
          // and isCurrentSiteMatch() all reference the same site when the initial/query site is absent.
          const resolvedSiteId = this.selectedSite().id;
          if (resolvedSiteId) {
            this.selectedSiteId.set(resolvedSiteId);
          }
          this.fetchSiteActivity(false);
        } else {
          this.sites.set([]);
          this.isImageLoading.set(false);
          this.chartState.set('error');
          this.heatState.set('error');
          this.chartError.set('No industrial sites were returned by the backend API.');
          this.errorType.set('general');
          this.errorMessage.set('No industrial sites were returned by the backend API.');
        }
      },
      error: (err) => {
        this.sites.set([]);
        this.isImageLoading.set(false);
        this.chartState.set('error');
        this.heatState.set('error');
        this.chartError.set(err?.error?.message || err?.message || 'Failed to load industrial sites from backend API.');
        this.handleError(err);
      }
    });
  }

  fetchSiteActivity(refresh: boolean = false): void {
    this.stopSyncPolling();
    if (refresh) {
      this.isRefreshing.set(true);
    }
    this.errorMessage.set(null);
    this.errorType.set(null);

    const siteId = this.selectedSite().id || this.selectedSiteId();
    this.triggerImageAndDetectionLoad(siteId, refresh);
    this.triggerChartLoad(siteId, refresh);
    if (this.activeSignalTab() === 'furnaceHeat' && this.hasFurnaceHeat()) {
      this.triggerHeatLoad(siteId, refresh);
    }
    if (this.isPortSite()) {
      this.triggerPortTrafficLoad(siteId, refresh);
    } else {
      this.portTraffic.set(null);
      this.portTrafficState.set('idle');
      this.portTrafficError.set(null);
    }
  }

  triggerPortTrafficLoad(siteId: string = this.selectedSite().id, refresh: boolean = false): void {
    this.portTrafficError.set(null);
    this.portTrafficState.set('loading');
    this.portTrafficLoad$.next({ siteId, refresh });
  }

  retryPortTraffic(): void {
    this.triggerPortTrafficLoad(this.selectedSite().id, true);
  }

  setActivePortTab(tab: 'inbound' | 'passing' | 'berthed' | 'anchored'): void {
    this.activePortTab.set(tab);
  }

  private triggerImageAndDetectionLoad(siteId: string, refresh: boolean): void {
    this.isImageLoading.set(true);
    this.imageLoad$.next({ siteId, refresh });
    if (this.isOilGasSite()) {
      this.isDetecting.set(true);
      this.detectionLoad$.next({ siteId, refresh });
    } else {
      this.isDetecting.set(false);
      this.detection.set(null);
    }
  }

  selectSignalTab(tab: 'no2' | 'furnaceHeat'): void {
    if (tab === 'furnaceHeat' && !this.hasFurnaceHeat()) {
      return;
    }
    this.activeSignalTab.set(tab);
    if (tab === 'furnaceHeat' && this.heatState() === 'idle') {
      this.triggerHeatLoad(this.selectedSite().id, false);
    }
  }

  triggerHeatLoad(siteId: string = this.selectedSite().id, refresh: boolean = false): void {
    this.stopHeatPolling();
    this.heatSeries.set(null);
    this.heatChartOptions = {};
    this.heatError.set(null);
    this.heatState.set('loading');
    this.startHeatElapsedTimer();
    this.heatLoad$.next({ siteId, refresh });
  }

  private scheduleHeatPoll(siteId: string): void {
    this.stopHeatPolling();
    this.heatPollTimer = setTimeout(() => {
      if (this.selectedSite().id === siteId && this.activeSignalTab() === 'furnaceHeat') {
        this.heatLoad$.next({ siteId, refresh: false });
      }
    }, 10000);
  }

  private stopHeatPolling(): void {
    if (this.heatPollTimer) {
      clearTimeout(this.heatPollTimer);
      this.heatPollTimer = null;
    }
  }

  retryHeat(): void {
    this.triggerHeatLoad(this.selectedSite().id, false);
  }

  private prepareChartLoadingState(): void {
    this.stopSyncPolling();
    this.no2Series.set(null);
    this.syncStatus.set(null);
    this.chartOptions = {};
    this.chartError.set(null);
    this.chartState.set('loading');
    this.startChartElapsedTimer();
  }

  triggerChartLoad(siteId: string = this.selectedSite().id, refresh: boolean = false): void {
    this.prepareChartLoadingState();
    this.chartLoad$.next({ siteId, refresh });
  }

  retryChart(): void {
    this.triggerChartLoad(this.selectedSite().id, false);
  }

  private startChartElapsedTimer(): void {
    this.stopChartElapsedTimer();
    this.chartElapsedSeconds.set(0);
    this.chartElapsedTimer = setInterval(() => {
      this.chartElapsedSeconds.update(s => s + 1);
    }, 1000);
  }

  private stopChartElapsedTimer(): void {
    if (this.chartElapsedTimer) {
      clearInterval(this.chartElapsedTimer);
      this.chartElapsedTimer = null;
    }
  }

  private startHeatElapsedTimer(): void {
    this.stopHeatElapsedTimer();
    this.heatElapsedSeconds.set(0);
    this.heatElapsedTimer = setInterval(() => {
      this.heatElapsedSeconds.update(s => s + 1);
    }, 1000);
  }

  private stopHeatElapsedTimer(): void {
    if (this.heatElapsedTimer) {
      clearInterval(this.heatElapsedTimer);
      this.heatElapsedTimer = null;
    }
  }

  private formatChartError(error: any): string {
    if (error?.name === 'TimeoutError') {
      return 'Request timed out after 15 minutes while waiting for Copernicus NO₂ data.';
    }
    const status = error?.status;
    const msg = error?.error?.message || error?.message || 'Unable to load satellite NO₂ data.';
    if (status === 401) {
      return `Copernicus authentication failed: ${msg}`;
    }
    if (status === 429) {
      return `Copernicus rate limit reached (HTTP 429): ${msg}`;
    }
    return msg;
  }

  retrySync(): void {
    const siteId = this.selectedSite().id;
    this.stopSyncPolling();
    this.isRefreshing.set(true);
    this.satelliteService.startSiteSync(siteId, false).subscribe({
      next: (st) => {
        this.isRefreshing.set(false);
        this.syncStatus.set(st);
        if (st.state === 'Syncing') {
          this.startSyncPolling(siteId);
        } else if (st.state === 'Ready') {
          this.reloadOverlaySeries(siteId);
        }
      },
      error: (err) => {
        this.isRefreshing.set(false);
        this.syncStatus.update(cur => cur ? { ...cur, lastError: err?.message || 'Retry failed' } : null);
      }
    });
  }

  private startSyncPolling(siteId: string): void {
    this.stopSyncPolling();
    this.syncPollTimer = setInterval(() => {
      this.satelliteService.getSyncStatus(siteId).subscribe({
        next: (st) => {
          if (!this.isCurrentSiteMatch(siteId, st?.siteId)) {
            this.stopSyncPolling();
            return;
          }
          this.syncStatus.set(st);
          if (st.state === 'Ready') {
            this.stopSyncPolling();
            this.reloadOverlaySeries(siteId);
          } else if (st.state !== 'Syncing') {
            this.stopSyncPolling();
            if ((st.monthsDone ?? 0) > 0) {
              this.reloadOverlaySeries(siteId);
            }
          }
        },
        error: () => {
          // Keep polling quietly on transient network hiccups
        }
      });
    }, 12000);
  }

  private stopSyncPolling(): void {
    if (this.syncPollTimer) {
      clearInterval(this.syncPollTimer);
      this.syncPollTimer = null;
    }
  }

  private reloadOverlaySeries(siteId: string): void {
    this.satelliteService.getNo2Series(siteId, 24, false).subscribe({
      next: (series) => {
        if (!this.isCurrentSiteMatch(siteId, series?.siteId, series?.companySymbol)) {
          return;
        }
        this.no2Series.set(series);
        this.syncStatus.set(series.syncStatus ?? null);
        if (!series || !series.points || series.points.length === 0) {
          this.chartOptions = {};
          this.chartState.set('empty');
          return;
        }
        this.buildNo2Chart(series);
        this.chartState.set('ready');
      }
    });
  }

  ngAfterViewInit(): void {
    if (this.viewMode() === 'interactive') {
      setTimeout(() => {
        this.initCardMap();
      }, 100);
    }
  }

  private cardResizeObserver: ResizeObserver | null = null;
  private modalResizeObserver: ResizeObserver | null = null;
  private visibilityListenerAttached = false;
  private readonly onVisibilityChange = (): void => {
    if (document.visibilityState === 'visible' && this.viewMode() === 'interactive') {
      setTimeout(() => {
        this.ensureMapHealthy('card');
        if (this.isImageModalOpen()) {
          this.ensureMapHealthy('modal');
        }
      }, 100);
    }
  };

  ngOnDestroy(): void {
    this.stopSyncPolling();
    this.stopHeatPolling();
    this.stopChartElapsedTimer();
    this.stopHeatElapsedTimer();
    this.streamSubs.unsubscribe();
    if (this.visibilityListenerAttached) {
      document.removeEventListener('visibilitychange', this.onVisibilityChange);
      this.visibilityListenerAttached = false;
    }
    this.destroyMap('card');
    this.destroyMap('modal');
  }

  setViewMode(mode: 'interactive' | 'static'): void {
    this.viewMode.set(mode);
    if (mode === 'static') {
      // @if removes the map DOM elements in static mode; clean up instances so switching back mounts cleanly
      this.destroyMap('card');
      this.destroyMap('modal');
    } else {
      setTimeout(() => {
        this.initCardMap();
        if (this.isImageModalOpen()) {
          this.initModalMap();
        }
      }, 100);
    }
  }

  private destroyMap(target: 'card' | 'modal'): void {
    if (target === 'card') {
      if (this.cardResizeObserver) {
        this.cardResizeObserver.disconnect();
        this.cardResizeObserver = null;
      }
    } else {
      if (this.modalResizeObserver) {
        this.modalResizeObserver.disconnect();
        this.modalResizeObserver = null;
      }
    }

    const map = target === 'card' ? this.cardMap : this.modalMap;
    if (map) {
      try { map.remove(); } catch { }
      if (target === 'card') {
        this.cardMap = null;
      } else {
        this.modalMap = null;
      }
    }
  }

  private ensureMapHealthy(target: 'card' | 'modal'): void {
    const map = target === 'card' ? this.cardMap : this.modalMap;
    if (!map) return;

    try {
      const canvas = map.getCanvas();
      const gl = canvas?.getContext('webgl2') || canvas?.getContext('webgl');
      if (!gl || gl.isContextLost()) {
        let savedCenter: [number, number] | null = null;
        let savedZoom: number | null = null;
        try {
          const c = map.getCenter();
          savedCenter = [c.lng, c.lat];
          savedZoom = map.getZoom();
        } catch { }
        this.recreateInteractiveMap(target, savedCenter, savedZoom);
        return;
      }

      map.resize();
      map.triggerRepaint();
    } catch {
      this.recreateInteractiveMap(target, null, null);
    }
  }

  private recreateInteractiveMap(
    target: 'card' | 'modal',
    savedCenter: [number, number] | null,
    savedZoom: number | null
  ): void {
    this.destroyMap(target);
    if (target === 'card') {
      if (this.viewMode() === 'interactive') {
        this.cardMap = this.createInteractiveMap('card', 'mapboxCardMap', savedZoom ?? 14.8, 25, savedCenter);
      }
    } else if (this.isImageModalOpen() && this.viewMode() === 'interactive') {
      this.modalMap = this.createInteractiveMap('modal', 'mapboxModalMap', savedZoom ?? 15.0, 35, savedCenter);
    }
  }

  private resetSiteVisualState(): void {
    this.stopSyncPolling();
    this.stopHeatPolling();
    this.stopHeatElapsedTimer();
    this.destroyMap('card');
    this.destroyMap('modal');
    this.satelliteImage.set(null);
    this.no2Series.set(null);
    this.heatSeries.set(null);
    this.syncStatus.set(null);
    this.chartOptions = {};
    this.heatChartOptions = {};
    this.chartError.set(null);
    this.heatError.set(null);
    this.chartState.set('loading');
    this.heatState.set('idle');
    this.heatElapsedSeconds.set(0);
    this.portTraffic.set(null);
    this.portTrafficState.set('idle');
    this.portTrafficError.set(null);
    this.portVesselSearch.set('');
    this.activePortTab.set('inbound');
    this.activeSignalTab.set('no2');
    this.startChartElapsedTimer();
    this.errorMessage.set(null);
    this.errorType.set(null);
    this.detection.set(null);
    this.selectedDetectedObject.set(null);
    this.isImageModalOpen.set(false);
    this.utilizationChartOptions = {};
    this.hasUtilizationData.set(false);
    this.hasRevenueOverlay.set(false);
    this.cardZoom.set(1);
    this.cardPan.set({ x: 0, y: 0 });
    this.modalZoom.set(1);
    this.modalPan.set({ x: 0, y: 0 });
  }

  retryImage(): void {
    this.errorMessage.set(null);
    this.errorType.set(null);
    this.triggerImageAndDetectionLoad(this.selectedSiteId(), false);
  }

  getSiteCountForSector(sector: string): number {
    if (sector === 'All') return this.sites().length;
    return this.sites().filter(s => (s.sector || 'Oil & Gas') === sector).length;
  }

  onSectorChange(sector: string): void {
    if (!sector || sector === this.selectedSector()) {
      return;
    }
    this.selectedSector.set(sector);
    const matching = this.filteredSites();
    if (matching.length > 0 && !matching.some(s => s.id === this.selectedSite().id)) {
      this.onSiteChange(matching[0].id);
    }
  }

  onSiteChange(newSiteId: string): void {
    if (!newSiteId || newSiteId === this.selectedSite().id) {
      return;
    }
    this.selectedSiteId.set(newSiteId);
    this.resetSiteVisualState();
    this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { site: newSiteId },
      queryParamsHandling: 'merge'
    });
    this.fetchSiteActivity(false);
  }

  refreshData(): void {
    this.fetchSiteActivity(true);
  }

  fetchFacilityDetection(refresh: boolean = false): void {
    this.isDetecting.set(true);
    const siteId = this.selectedSiteId();
    this.satelliteService.getDetection(siteId, refresh).subscribe({
      next: (res) => {
        this.detection.set(res);
        this.isDetecting.set(false);
        if (this.cardMap) this.updateMapboxDetections(this.cardMap);
        if (this.modalMap) this.updateMapboxDetections(this.modalMap);
      },
      error: (err) => {
        console.warn('Facility detection service error:', err);
        this.isDetecting.set(false);
      }
    });
  }

  toggleDetections(): void {
    this.showDetections.update(v => !v);
    if (this.cardMap) this.updateMapboxDetections(this.cardMap);
    if (this.modalMap) this.updateMapboxDetections(this.modalMap);
  }

  initCardMap(): void {
    this.cardMap = this.createInteractiveMap('card', 'mapboxCardMap', 14.8, 25);
  }

  initModalMap(): void {
    this.modalMap = this.createInteractiveMap('modal', 'mapboxModalMap', 15.0, 35);
  }

  private buildSatelliteStyle(): any {
    const token = this.mapboxToken;
    return {
      version: 8,
      sources: {
        'mapbox-satellite-hd': {
          type: 'raster',
          tiles: [
            `https://api.mapbox.com/styles/v1/mapbox/satellite-v9/tiles/512/{z}/{x}/{y}@2x?access_token=${token}`
          ],
          tileSize: 512,
          minzoom: 0,
          maxzoom: 20,
          attribution: '© Mapbox © Maxar © OpenStreetMap'
        }
      },
      layers: [
        {
          id: 'background',
          type: 'background',
          paint: { 'background-color': '#090d16' }
        },
        {
          id: 'satellite-tiles',
          type: 'raster',
          source: 'mapbox-satellite-hd',
          minzoom: 0,
          maxzoom: 22,
          paint: {
            'raster-fade-duration': 100
          }
        }
      ]
    };
  }

  private createInteractiveMap(
    target: 'card' | 'modal',
    containerId: string,
    initialZoom: number,
    fitPadding: number,
    overrideCenter: [number, number] | null = null
  ): any {
    if (typeof mapboxgl === 'undefined' || !this.mapboxToken) {
      if (typeof mapboxgl === 'undefined') {
        console.warn('Mapbox GL JS is not available yet');
      }
      return target === 'card' ? this.cardMap : this.modalMap;
    }

    const container = document.getElementById(containerId);
    if (!container) {
      return target === 'card' ? this.cardMap : this.modalMap;
    }

    const existing = target === 'card' ? this.cardMap : this.modalMap;
    if (existing) {
      try {
        if (existing.getContainer() === container && container.childElementCount > 0) {
          existing.resize();
          existing.triggerRepaint();
          return existing;
        }
      } catch { }
      this.destroyMap(target);
    }

    if (!this.visibilityListenerAttached) {
      document.addEventListener('visibilitychange', this.onVisibilityChange);
      this.visibilityListenerAttached = true;
    }

    mapboxgl.accessToken = this.mapboxToken;

    const bbox = this.selectedSite().boundingBox || [69.820, 22.300, 69.910, 22.390];
    const [minLon, minLat, maxLon, maxLat] = bbox;
    const centerLon = overrideCenter ? overrideCenter[0] : (minLon + maxLon) / 2;
    const centerLat = overrideCenter ? overrideCenter[1] : (minLat + maxLat) / 2;

    // Strict boundary buffer: ~15% buffer around the target refinery complex
    const bufferLon = (maxLon - minLon) * 0.15;
    const bufferLat = (maxLat - minLat) * 0.15;
    const maxBounds = [
      [minLon - bufferLon, minLat - bufferLat],
      [maxLon + bufferLon, maxLat + bufferLat]
    ];

    const map = this.ngZone.runOutsideAngular(() => {
      const instance = new mapboxgl.Map({
        container: containerId,
        style: this.buildSatelliteStyle(),
        center: [centerLon, centerLat],
        zoom: initialZoom,
        minZoom: 13.0, // Strict Zoom Out limit (stops at full refinery complex)
        maxZoom: 19.5, // High-res optical tiles down to individual tank detail
        maxBounds: maxBounds, // Strict boundary lock: cannot pan away to world/India
        preserveDrawingBuffer: true, // Prevent Chrome compositor from clearing WebGL buffer when idle
        maxTileCacheSize: 32, // Keep GPU texture memory bounded to avoid WebGL context eviction
        attributionControl: false
      });

      instance.addControl(new mapboxgl.NavigationControl({ showCompass: true }), 'top-right');
      instance.addControl(new mapboxgl.AttributionControl({ compact: true }), 'bottom-right');

      instance.on('error', (e: any) => {
        console.warn(`Mapbox (${target}) tile/map error:`, e?.error || e);
      });

      instance.on('load', () => {
        (instance as any).__ready = true;
        instance.resize();
        if (!overrideCenter) {
          instance.fitBounds([
            [minLon, minLat],
            [maxLon, maxLat]
          ], { padding: fitPadding, duration: 800 });
        }
        this.updateMapboxDetections(instance);
      });

      const canvas = instance.getCanvas();
      if (canvas) {
        canvas.addEventListener('webglcontextlost', (e: Event) => {
          e.preventDefault();
          console.warn(`Mapbox (${target}) WebGL context lost — recovering automatically`);
          let savedC: [number, number] | null = null;
          let savedZ: number | null = null;
          try {
            const c = instance.getCenter();
            savedC = [c.lng, c.lat];
            savedZ = instance.getZoom();
          } catch { }

          setTimeout(() => {
            const active = target === 'card' ? this.cardMap : this.modalMap;
            if (active === instance) {
              const gl = canvas.getContext('webgl2') || canvas.getContext('webgl');
              if (!gl || gl.isContextLost()) {
                this.recreateInteractiveMap(target, savedC, savedZ);
              } else {
                instance.triggerRepaint();
              }
            }
          }, 500);
        }, false);

        canvas.addEventListener('webglcontextrestored', () => {
          try {
            instance.resize();
            instance.triggerRepaint();
            this.updateMapboxDetections(instance);
          } catch { }
        }, false);
      }

      if (typeof ResizeObserver !== 'undefined') {
        const ro = new ResizeObserver(() => {
          try {
            instance.resize();
            instance.triggerRepaint();
          } catch { }
        });
        ro.observe(container);
        if (target === 'card') {
          this.cardResizeObserver = ro;
        } else {
          this.modalResizeObserver = ro;
        }
      }

      return instance;
    });

    return map;
  }

  private updateMapboxDetections(map: any): void {
    if (!map || (!(map as any).__ready && !map.isStyleLoaded())) return;

    const objects = this.filteredDetectedObjects();
    const bbox = this.selectedSite().boundingBox || [69.820, 22.300, 69.910, 22.390];
    const [minLon, minLat, maxLon, maxLat] = bbox;

    // Project normalized image percentages (0-100) using the same Web Mercator square fit
    // that Mapbox Static API uses when rendering a square image from the configured bounding box.
    const degToRad = Math.PI / 180;
    const radToDeg = 180 / Math.PI;
    const mercY = (lat: number) => Math.log(Math.tan(Math.PI / 4 + (lat * degToRad) / 2));
    const invMercY = (y: number) => (2 * Math.atan(Math.exp(y)) - Math.PI / 2) * radToDeg;

    const xMin = minLon * degToRad;
    const xMax = maxLon * degToRad;
    const yMin = mercY(minLat);
    const yMax = mercY(maxLat);
    const imgW = this.satelliteImage()?.width || 1280;
    const imgH = this.satelliteImage()?.height || 1280;
    const aspect = imgH > 0 ? imgW / imgH : 1;

    const dx = xMax - xMin;
    const dy = yMax - yMin;
    const spanY = Math.max(dy, dx / aspect);
    const spanX = spanY * aspect;
    const cx = (xMin + xMax) / 2;
    const cy = (yMin + yMax) / 2;

    const features = objects.map(obj => {
      const leftLon = (cx + ((obj.x / 100.0) - 0.5) * spanX) * radToDeg;
      const rightLon = (cx + (((obj.x + obj.width) / 100.0) - 0.5) * spanX) * radToDeg;
      const topLat = invMercY(cy + (0.5 - (obj.y / 100.0)) * spanY);
      const bottomLat = invMercY(cy + (0.5 - ((obj.y + obj.height) / 100.0)) * spanY);
      const centerLon = (leftLon + rightLon) / 2;
      const centerLat = (topLat + bottomLat) / 2;

      return {
        type: 'Feature',
        geometry: {
          type: 'Polygon',
          coordinates: [[
            [leftLon, topLat],
            [rightLon, topLat],
            [rightLon, bottomLat],
            [leftLon, bottomLat],
            [leftLon, topLat]
          ]]
        },
        properties: {
          id: obj.id,
          label: obj.label,
          category: obj.category,
          confidence: Math.round(obj.confidence * 100),
          description: obj.description || '',
          centerLon,
          centerLat
        }
      };
    });

    const geojsonData = {
      type: 'FeatureCollection',
      features: features
    };

    const source = map.getSource('detections-source');
    if (source) {
      source.setData(geojsonData);
    } else {
      map.addSource('detections-source', {
        type: 'geojson',
        data: geojsonData
      });

      map.addLayer({
        id: 'detections-fill',
        type: 'fill',
        source: 'detections-source',
        paint: {
          'fill-color': '#06b6d4',
          'fill-opacity': 0.22
        }
      });

      map.addLayer({
        id: 'detections-outline',
        type: 'line',
        source: 'detections-source',
        paint: {
          'line-color': '#06b6d4',
          'line-width': 2.5
        }
      });

      map.on('click', 'detections-fill', (e: any) => {
        if (!e.features || !e.features[0]) return;
        const props = e.features[0].properties;
        const desc = props.description ? `<p style="margin:4px 0 0 0;font-size:12px;color:#cbd5e1;">${props.description}</p>` : '';
        new mapboxgl.Popup({ offset: 10, className: 'mapbox-dark-popup' })
          .setLngLat(e.lngLat)
          .setHTML(`
            <div style="font-family:Inter,sans-serif;color:#f8fafc;padding:4px;">
              <div style="font-weight:700;font-size:14px;color:#38bdf8;">${props.label}</div>
              <div style="font-size:12px;color:#94a3b8;margin-top:2px;">Category: <b>${props.category}</b> | Confidence: <b>${props.confidence}%</b></div>
              ${desc}
            </div>
          `)
          .addTo(map);
      });

      map.on('mouseenter', 'detections-fill', () => {
        map.getCanvas().style.cursor = 'pointer';
      });
      map.on('mouseleave', 'detections-fill', () => {
        map.getCanvas().style.cursor = '';
      });
    }

    const visibility = this.showDetections() ? 'visible' : 'none';
    if (map.getLayer('detections-fill')) {
      map.setLayoutProperty('detections-fill', 'visibility', visibility);
    }
    if (map.getLayer('detections-outline')) {
      map.setLayoutProperty('detections-outline', 'visibility', visibility);
    }
  }

  selectObject(obj: DetectedFacilityObject | null, e?: Event): void {
    if (e) e.stopPropagation();
    this.selectedDetectedObject.set(obj);
  }

  private buildNo2Chart(series: MonthlyNo2Series): void {
    if (!series || !series.points || series.points.length === 0) {
      this.chartOptions = {};
      return;
    }

    this.buildOverlayChart(series);
  }

  private formatShortMonth(monthStr: string): string {
    const [yrStr, moStr] = monthStr.split('-');
    const names = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
    const mo = Number(moStr);
    if (yrStr && mo >= 1 && mo <= 12) {
      return `${names[mo - 1]} '${yrStr.slice(-2)}`;
    }
    return monthStr;
  }

  private buildOverlayChart(series: MonthlyNo2Series): void {
    const displayPoints = (series.points || []).slice(-this.chartDisplayMonths);
    const categories = displayPoints.map(p => this.formatShortMonth(p.month));
    const minValidDays = series.minValidDaysPerMonth ?? 8;
    const isDark = typeof document !== 'undefined' &&
      (document.documentElement.classList.contains('dark-theme') ||
        document.body.classList.contains('dark-theme') ||
        document.documentElement.getAttribute('data-theme') === 'dark');

    const thisYearData: any[] = [];
    const lastYearData: any[] = [];
    const cloudGapIndices: number[] = [];

    displayPoints.forEach((pt, i) => {
      const thisDays = pt.validDaysCount ?? 0;
      const lastDays = pt.lastYearValidDaysCount ?? 0;
      const thisValid = !!pt.hasValidData &&
        thisDays >= minValidDays &&
        pt.siteSignalMicromol !== null &&
        pt.siteSignalMicromol !== undefined;
      const lastValid = !!pt.lastYearHasValidData &&
        lastDays >= minValidDays &&
        pt.lastYearSiteSignalMicromol !== null &&
        pt.lastYearSiteSignalMicromol !== undefined;

      if (!thisValid && !lastValid) {
        cloudGapIndices.push(i);
      } else if (!thisValid || !lastValid) {
        // Also shade months where either year has < 8 valid days and break that line
        cloudGapIndices.push(i);
      }

      if (!thisValid) {
        thisYearData.push({
          x: i,
          y: null,
          isNoData: true,
          isUnreliable: false,
          pointRef: pt
        });
      } else {
        const rawThis = +pt.siteSignalMicromol!.toFixed(1);
        const unreliableThis = !!pt.isUnreliable;
        thisYearData.push({
          x: i,
          y: Math.max(0, rawThis),
          rawVal: rawThis,
          isNoData: false,
          isUnreliable: unreliableThis,
          pointRef: pt,
          marker: unreliableThis
            ? {
              enabled: true,
              radius: 4.5,
              symbol: 'circle',
              fillColor: isDark ? '#0f172a' : '#ffffff',
              lineColor: '#94a3b8',
              lineWidth: 2.5
            }
            : {
              enabled: true,
              radius: 4.5,
              symbol: 'circle',
              fillColor: '#0284c7',
              lineColor: '#ffffff',
              lineWidth: 1.5
            }
        });
      }

      if (!lastValid) {
        lastYearData.push({
          x: i,
          y: null,
          isNoData: true,
          isUnreliable: false,
          pointRef: pt
        });
      } else {
        const rawLast = +pt.lastYearSiteSignalMicromol!.toFixed(1);
        const unreliableLast = !!pt.lastYearIsUnreliable;
        lastYearData.push({
          x: i,
          y: Math.max(0, rawLast),
          rawVal: rawLast,
          isNoData: false,
          isUnreliable: unreliableLast,
          pointRef: pt,
          marker: unreliableLast
            ? {
              enabled: true,
              radius: 4,
              symbol: 'circle',
              fillColor: isDark ? '#0f172a' : '#ffffff',
              lineColor: '#94a3b8',
              lineWidth: 2.5
            }
            : {
              enabled: true,
              radius: 3.5,
              symbol: 'circle',
              fillColor: '#94a3b8',
              lineColor: isDark ? '#0f172a' : '#ffffff',
              lineWidth: 1
            }
        });
      }
    });

    // Shade cloud gaps (< 8 valid days) lightly with label "No data (clouds)" once per contiguous gap
    const cloudPlotBands: Highcharts.XAxisPlotBandsOptions[] = [];
    let spanStart: number | null = null;
    for (let k = 0; k <= cloudGapIndices.length; k++) {
      const idx = k < cloudGapIndices.length ? cloudGapIndices[k] : -99;
      if (spanStart === null) {
        spanStart = idx;
      } else if (idx !== cloudGapIndices[k - 1] + 1) {
        const spanEnd = cloudGapIndices[k - 1];
        cloudPlotBands.push({
          from: spanStart - 0.38,
          to: spanEnd + 0.38,
          color: 'rgba(148, 163, 184, 0.09)',
          label: {
            text: 'No data (clouds)',
            align: 'center',
            verticalAlign: 'middle',
            style: { color: '#94a3b8', fontSize: '9.5px', fontStyle: 'italic' }
          }
        });
        spanStart = k < cloudGapIndices.length ? idx : null;
      }
    }

    const yCandidates: number[] = [0];
    thisYearData.forEach(a => { if (a.y !== null) yCandidates.push(a.y); });
    lastYearData.forEach(a => { if (a.y !== null) yCandidates.push(a.y); });
    const yMax = Math.ceil((Math.max(...yCandidates) + 5) / 10) * 10;

    this.chartOptions = {
      chart: {
        backgroundColor: 'transparent',
        spacing: [16, 15, 16, 10],
        style: { fontFamily: "'Inter', system-ui, -apple-system, sans-serif" }
      },
      title: { text: undefined },
      credits: { enabled: false },
      legend: { enabled: false },
      xAxis: {
        categories,
        plotBands: cloudPlotBands,
        tickInterval: 1,
        tickLength: 4,
        tickWidth: 1,
        tickColor: 'rgba(148, 163, 184, 0.35)',
        labels: {
          step: 1,
          style: { color: '#64748b', fontSize: '10px', fontWeight: '600' }
        },
        lineColor: 'rgba(148, 163, 184, 0.25)'
      },
      yAxis: {
        min: 0,
        max: yMax,
        title: {
          text: 'NO₂ over plant area (µmol/m²)',
          style: { color: '#64748b', fontSize: '11px', fontWeight: '600' }
        },
        gridLineColor: 'rgba(148, 163, 184, 0.12)',
        gridLineDashStyle: 'Dash',
        labels: {
          style: { color: '#64748b', fontSize: '11px' },
          formatter: function () {
            return `${Math.round(Number(this.value))}`;
          }
        }
      },
      tooltip: {
        shared: true,
        useHTML: true,
        backgroundColor: '#0f172a',
        borderColor: '#0284c7',
        borderRadius: 8,
        padding: 12,
        formatter: (function (this: any) {
          const pts = this.points || (this.point ? [this.point] : []);
          const idx = pts[0]?.point?.index ?? pts[0]?.x ?? -1;
          if (idx < 0 || idx >= displayPoints.length) return '';
          const pt = displayPoints[idx];
          const thisEntry = thisYearData[idx];
          const lastEntry = lastYearData[idx];

          const thisLine = thisEntry.isNoData
            ? `<div style="color:#94a3b8;font-size:11px;">This year (${pt.monthLabel}): <b>No data (clouds)</b> (${pt.validDaysCount}/${minValidDays} valid days)</div>`
            : thisEntry.isUnreliable
              ? `<div style="color:#94a3b8;font-size:11px;">This year (${pt.monthLabel}): <b>${thisEntry.rawVal} µmol/m²</b> · <i>Reading not reliable</i> (${pt.validDaysCount} valid days)</div>`
              : `<div style="color:#38bdf8;font-size:12px;">This year (${pt.monthLabel}): <b>${thisEntry.rawVal} µmol/m²</b> (${pt.validDaysCount} valid days)</div>`;

          const lastLabel = pt.lastYearMonthLabel || 'Last year';
          const lastLine = lastEntry.isNoData
            ? `<div style="color:#94a3b8;font-size:11px;margin-top:3px;">Last year (${lastLabel}): <b>No data (clouds)</b> (${pt.lastYearValidDaysCount}/${minValidDays} valid days)</div>`
            : lastEntry.isUnreliable
              ? `<div style="color:#94a3b8;font-size:11px;margin-top:3px;">Last year (${lastLabel}): <b>${lastEntry.rawVal} µmol/m²</b> · <i>Reading not reliable</i> (${pt.lastYearValidDaysCount} valid days)</div>`
              : `<div style="color:#cbd5e1;font-size:12px;margin-top:3px;">Last year (${lastLabel}): <b>${lastEntry.rawVal} µmol/m²</b> (${pt.lastYearValidDaysCount} valid days)</div>`;

          const diffLine = pt.diffPercent !== null && pt.diffPercent !== undefined
            ? `<div style="color:#f8fafc;font-size:11.5px;margin-top:5px;font-weight:600;">Difference: ${pt.diffPercent >= 0 ? '+' : ''}${pt.diffPercent.toFixed(1)}% vs a year earlier</div>`
            : `<div style="color:#94a3b8;font-size:11px;margin-top:5px;">Difference: ${(thisEntry.isUnreliable || lastEntry.isUnreliable) ? 'Reading not reliable' : 'Not enough valid data to compare'}</div>`;

          return `
            <div style="font-family:Inter,sans-serif;min-width:250px;">
              <div style="font-weight:700;color:#f8fafc;font-size:13px;margin-bottom:5px;">${pt.monthLabel}</div>
              ${thisLine}
              ${lastLine}
              ${diffLine}
            </div>
          `;
        }) as any
      },
      series: [
        {
          name: 'Last year (1 year earlier)',
          type: 'line',
          data: lastYearData,
          color: '#94a3b8',
          lineWidth: 2,
          dashStyle: 'Dash',
          connectNulls: false,
          zoneAxis: 'x',
          zones: this.buildLineSegmentZones(lastYearData, 'Dash'),
          zIndex: 2
        } as any,
        {
          name: 'This year (last 12 months)',
          type: 'line',
          data: thisYearData,
          color: '#0284c7',
          lineWidth: 3,
          connectNulls: false,
          zoneAxis: 'x',
          zones: this.buildLineSegmentZones(thisYearData, 'Solid'),
          zIndex: 3
        } as any
      ]
    };

    this.updateChartFlag = true;
  }

  private buildFurnaceHeatChart(series: FurnaceHeatSeries): void {
    const displayPoints = (series.points || []).slice(-this.chartDisplayMonths);
    const categories = displayPoints.map(p => this.formatShortMonth(p.month));
    const isDark = typeof document !== 'undefined' &&
      (document.documentElement.classList.contains('dark-theme') ||
        document.body.classList.contains('dark-theme') ||
        document.documentElement.getAttribute('data-theme') === 'dark');

    const thisYearData: any[] = [];
    const lastYearData: any[] = [];
    const controlData: any[] = [];
    const cloudGapIndices: number[] = [];

    displayPoints.forEach((pt, i) => {
      const thisMissing = pt.isMonsoonCloudGap || pt.hotPixelCount === null || pt.hotPixelCount === undefined;
      const lastMissing = pt.lastYearHotPixelCount === null || pt.lastYearHotPixelCount === undefined;
      const ctrlMissing = pt.controlHotPixelCount === null || pt.controlHotPixelCount === undefined;

      if (thisMissing) {
        cloudGapIndices.push(i);
      }

      if (thisMissing) {
        thisYearData.push({
          x: i,
          y: null,
          isNoData: true,
          isUnreliable: false,
          pointRef: pt
        });
      } else {
        const val = pt.hotPixelCount!;
        const unreliable = !pt.hasValidData || !!pt.isUnreliable;
        thisYearData.push({
          x: i,
          y: Math.max(0, val),
          rawVal: val,
          isNoData: false,
          isUnreliable: unreliable,
          pointRef: pt,
          marker: unreliable
            ? {
              enabled: true,
              radius: 4.5,
              symbol: 'circle',
              fillColor: isDark ? '#0f172a' : '#ffffff',
              lineColor: '#94a3b8',
              lineWidth: 2.5
            }
            : {
              enabled: true,
              radius: 4.5,
              symbol: 'circle',
              fillColor: '#d9730d',
              lineColor: '#ffffff',
              lineWidth: 1.5
            }
        });
      }

      if (lastMissing) {
        lastYearData.push({
          x: i,
          y: null,
          isNoData: true,
          isUnreliable: false,
          pointRef: pt
        });
      } else {
        const lastVal = pt.lastYearHotPixelCount!;
        const lastUnreliable = !pt.lastYearHasValidData || !!pt.lastYearIsUnreliable;
        lastYearData.push({
          x: i,
          y: Math.max(0, lastVal),
          rawVal: lastVal,
          isNoData: false,
          isUnreliable: lastUnreliable,
          pointRef: pt,
          marker: lastUnreliable
            ? {
              enabled: true,
              radius: 4,
              symbol: 'circle',
              fillColor: isDark ? '#0f172a' : '#ffffff',
              lineColor: '#94a3b8',
              lineWidth: 2.5
            }
            : {
              enabled: true,
              radius: 3.5,
              symbol: 'circle',
              fillColor: '#94a3b8',
              lineColor: isDark ? '#0f172a' : '#ffffff',
              lineWidth: 1
            }
        });
      }

      if (ctrlMissing) {
        controlData.push({ x: i, y: null, isNoData: true, pointRef: pt });
      } else {
        controlData.push({
          x: i,
          y: Math.max(0, pt.controlHotPixelCount!),
          rawVal: pt.controlHotPixelCount!,
          isNoData: false,
          pointRef: pt,
          marker: { enabled: false }
        });
      }
    });

    const cloudPlotBands: Highcharts.XAxisPlotBandsOptions[] = [];
    let spanStart: number | null = null;
    for (let k = 0; k <= cloudGapIndices.length; k++) {
      const idx = k < cloudGapIndices.length ? cloudGapIndices[k] : -99;
      if (spanStart === null) {
        spanStart = idx;
      } else if (idx !== cloudGapIndices[k - 1] + 1) {
        const spanEnd = cloudGapIndices[k - 1];
        cloudPlotBands.push({
          from: spanStart - 0.38,
          to: spanEnd + 0.38,
          color: 'rgba(148, 163, 184, 0.09)',
          label: {
            text: 'No data (clouds)',
            align: 'center',
            verticalAlign: 'middle',
            style: { color: '#94a3b8', fontSize: '9.5px', fontStyle: 'italic' }
          }
        });
        spanStart = k < cloudGapIndices.length ? idx : null;
      }
    }

    const yCandidates: number[] = [0];
    thisYearData.forEach(a => { if (a.y !== null) yCandidates.push(a.y); });
    lastYearData.forEach(a => { if (a.y !== null) yCandidates.push(a.y); });
    controlData.forEach(a => { if (a.y !== null) yCandidates.push(a.y); });
    const yMax = Math.max(10, Math.ceil((Math.max(...yCandidates) + 2) * 1.15));

    this.heatChartOptions = {
      chart: {
        backgroundColor: 'transparent',
        spacing: [16, 15, 16, 10],
        style: { fontFamily: "'Inter', system-ui, -apple-system, sans-serif" }
      },
      title: { text: undefined },
      credits: { enabled: false },
      legend: { enabled: false },
      xAxis: {
        categories,
        plotBands: cloudPlotBands,
        tickInterval: 1,
        tickLength: 4,
        tickWidth: 1,
        tickColor: 'rgba(148, 163, 184, 0.35)',
        labels: {
          step: 1,
          style: { color: '#64748b', fontSize: '10px', fontWeight: '600' }
        },
        lineColor: 'rgba(148, 163, 184, 0.25)'
      },
      yAxis: {
        min: 0,
        max: yMax,
        allowDecimals: false,
        title: {
          text: 'Hot pixels in plant area (count)',
          style: { color: '#64748b', fontSize: '11px', fontWeight: '600' }
        },
        gridLineColor: 'rgba(148, 163, 184, 0.12)',
        gridLineDashStyle: 'Dash',
        labels: {
          style: { color: '#64748b', fontSize: '11px' },
          formatter: function () {
            return `${Math.round(Number(this.value))}`;
          }
        }
      },
      tooltip: {
        shared: true,
        useHTML: true,
        backgroundColor: '#0f172a',
        borderColor: '#d9730d',
        borderRadius: 8,
        padding: 12,
        formatter: (function (this: any) {
          const pts = this.points || (this.point ? [this.point] : []);
          const idx = pts[0]?.point?.index ?? pts[0]?.x ?? -1;
          if (idx < 0 || idx >= displayPoints.length) return '';
          const pt = displayPoints[idx];
          const thisEntry = thisYearData[idx];
          const lastEntry = lastYearData[idx];

          const usableText = `${pt.usableDateCount ?? 0} usable ${(pt.usableDateCount ?? 0) === 1 ? 'date' : 'dates'}`;
          const ctrlText = pt.controlHotPixelCount !== null && pt.controlHotPixelCount !== undefined
            ? `${pt.controlHotPixelCount} px`
            : 'n/a';

          const unreliableTip = pt.unreliableReason ||
            'Reading not reliable: background area shows as many or more hot pixels than the plant (e.g. dry soil in spring)';

          const thisLine = thisEntry.isNoData
            ? `<div style="color:#94a3b8;font-size:11px;">Plant (${pt.monthLabel}): <b>No data (clouds)</b> (${usableText})</div>`
            : thisEntry.isUnreliable
              ? `<div style="color:#fbbf24;font-size:11px;">Plant (${pt.monthLabel}): <b>${thisEntry.rawVal} hot px</b> · Background: <b>${ctrlText}</b> (${usableText})<br/><i>${unreliableTip}</i></div>`
              : `<div style="color:#fb923c;font-size:12px;">Plant (${pt.monthLabel}): <b>${thisEntry.rawVal} hot px</b> · Background: <b>${ctrlText}</b> (${usableText})</div>`;

          const lastLabel = pt.lastYearMonthLabel || 'Last year';
          const lastLine = lastEntry.isNoData
            ? `<div style="color:#94a3b8;font-size:11px;margin-top:3px;">Same month last year (${lastLabel}): <b>No data</b></div>`
            : lastEntry.isUnreliable
              ? `<div style="color:#94a3b8;font-size:11px;margin-top:3px;">Same month last year (${lastLabel}): <b>${lastEntry.rawVal} hot px</b> · <i>Not reliable</i></div>`
              : `<div style="color:#cbd5e1;font-size:12px;margin-top:3px;">Same month last year (${lastLabel}): <b>${lastEntry.rawVal} hot px</b></div>`;

          const diffLine = pt.diffPercent !== null && pt.diffPercent !== undefined
            ? `<div style="color:#f8fafc;font-size:11.5px;margin-top:5px;font-weight:600;">Difference: ${pt.diffPercent >= 0 ? '+' : ''}${pt.diffPercent.toFixed(1)}% vs same month last year</div>`
            : '';

          return `
            <div style="font-family:Inter,sans-serif;min-width:260px;max-width:340px;white-space:normal;">
              <div style="font-weight:700;color:#f8fafc;font-size:13px;margin-bottom:5px;">${pt.monthLabel}</div>
              ${thisLine}
              ${lastLine}
              ${diffLine}
            </div>
          `;
        }) as any
      },
      series: [
        {
          name: 'Background area',
          type: 'line',
          data: controlData,
          color: '#64748b',
          lineWidth: 1.5,
          dashStyle: 'Dot',
          connectNulls: false,
          zIndex: 1
        } as any,
        {
          name: 'Same months a year earlier',
          type: 'line',
          data: lastYearData,
          color: '#94a3b8',
          lineWidth: 2,
          dashStyle: 'Dash',
          connectNulls: false,
          zoneAxis: 'x',
          zones: this.buildLineSegmentZones(lastYearData, 'Dash'),
          zIndex: 2
        } as any,
        {
          name: 'Plant area (last 12 months)',
          type: 'line',
          data: thisYearData,
          color: '#d9730d',
          lineWidth: 3,
          connectNulls: false,
          zoneAxis: 'x',
          zones: this.buildLineSegmentZones(thisYearData, 'Solid'),
          zIndex: 3
        } as any
      ]
    };

    this.updateHeatChartFlag = true;
  }

  private buildLineSegmentZones(
    data: Array<{ isUnreliable?: boolean; isNoData?: boolean }>,
    normalDashStyle: Highcharts.DashStyleValue = 'Solid'
  ): Highcharts.SeriesZonesOptionsObject[] {
    if (data.length < 2) return [];
    const zones: Highcharts.SeriesZonesOptionsObject[] = [];
    for (let i = 0; i < data.length - 1; i++) {
      const touchesUnreliable = !!data[i]?.isUnreliable || !!data[i + 1]?.isUnreliable;
      const dashStyle: Highcharts.DashStyleValue = touchesUnreliable ? 'Dot' : normalDashStyle;
      const boundary = i + 1;
      if (zones.length > 0 && zones[zones.length - 1].dashStyle === dashStyle) {
        zones[zones.length - 1].value = boundary;
      } else {
        zones.push({ value: boundary, dashStyle });
      }
    }
    const lastStyle: Highcharts.DashStyleValue = data[data.length - 1]?.isUnreliable ? 'Dot' : normalDashStyle;
    zones.push({ dashStyle: lastStyle });
    return zones;
  }

  private handleError(error: any): void {
    const status = error?.status;
    const errBody = error?.error;
    const errCode = errBody?.error || '';
    const component = errBody?.failingComponent || '';
    const details = errBody?.message || error?.message || 'Failed to connect to satellite backend services.';

    if (status === 401 || errCode === 'CopernicusCredentialsMissing' || errCode === 'CopernicusAuthenticationFailed') {
      this.errorType.set('credentials');
      this.errorMessage.set(
        'Copernicus Sentinel Hub credentials are missing or unauthorized. Set SentinelHub:ClientId and SentinelHub:ClientSecret via user-secrets or environment variables (CLIENT_ID, CLIENT_SECRET).'
      );
    } else if (status === 429 || errCode === 'CopernicusRateLimitExceeded') {
      this.errorType.set('ratelimit');
      this.errorMessage.set(
        'Copernicus API rate limit reached (HTTP 429). The system enforces safe request throttling; please wait a few moments and click Retry.'
      );
    } else if (status === 504 || errCode === 'SentinelHubTimeout') {
      this.errorType.set('network');
      this.errorMessage.set(
        `Sentinel Hub request timed out: ${details}`
      );
    } else if (errCode === 'SentinelHubImageError' || component === 'ProcessAPI_Image') {
      this.errorType.set('network');
      this.errorMessage.set(
        `Process API (Sentinel-2 image) failed: ${details}`
      );
    } else if (errCode === 'SentinelHubStatisticalError' || component === 'StatisticalAPI_NO2') {
      this.errorType.set('network');
      this.errorMessage.set(
        `Statistical API (Sentinel-5P NO₂) failed: ${details}`
      );
    } else if (status === 502 || errCode === 'CopernicusUpstreamError' || errCode === 'SentinelHubMultipleErrors') {
      this.errorType.set('network');
      this.errorMessage.set(
        `Copernicus Data Space Ecosystem upstream service returned an error (${details}). Please check your internet connection or verify credentials.`
      );
    } else {
      this.errorType.set('general');
      this.errorMessage.set(`Unable to load satellite activity data: ${details}`);
    }
  }

  // Zoom & Pan state for Card viewer
  cardZoom = signal<number>(1);
  cardPan = signal<{ x: number; y: number }>({ x: 0, y: 0 });
  isCardDragging = signal<boolean>(false);
  private cardDragStartX = 0;
  private cardDragStartY = 0;
  private cardStartPanX = 0;
  private cardStartPanY = 0;

  // Zoom & Pan state for Modal viewer
  modalZoom = signal<number>(1);
  modalPan = signal<{ x: number; y: number }>({ x: 0, y: 0 });
  isModalDragging = signal<boolean>(false);
  private modalDragStartX = 0;
  private modalDragStartY = 0;
  private modalStartPanX = 0;
  private modalStartPanY = 0;

  // Card Zoom Controls
  zoomInCard(e?: Event): void {
    if (e) e.stopPropagation();
    this.cardZoom.update(z => Math.min(4, +(z + 0.25).toFixed(2)));
  }

  zoomOutCard(e?: Event): void {
    if (e) e.stopPropagation();
    this.cardZoom.update(z => {
      const next = Math.max(1, +(z - 0.25).toFixed(2));
      if (next === 1) {
        this.cardPan.set({ x: 0, y: 0 });
      }
      return next;
    });
  }

  resetCardZoom(e?: Event): void {
    if (e) e.stopPropagation();
    this.cardZoom.set(1);
    this.cardPan.set({ x: 0, y: 0 });
  }

  onCardWheel(event: WheelEvent): void {
    event.preventDefault();
    const delta = event.deltaY < 0 ? 0.2 : -0.2;
    const current = this.cardZoom();
    const newZoom = Math.max(1, Math.min(4, +(current + delta).toFixed(2)));
    this.cardZoom.set(newZoom);
    if (newZoom === 1) {
      this.cardPan.set({ x: 0, y: 0 });
    }
  }

  onCardMouseDown(event: MouseEvent): void {
    if (this.cardZoom() <= 1) return;
    event.preventDefault();
    this.isCardDragging.set(true);
    this.cardDragStartX = event.clientX;
    this.cardDragStartY = event.clientY;
    this.cardStartPanX = this.cardPan().x;
    this.cardStartPanY = this.cardPan().y;
  }

  onCardMouseMove(event: MouseEvent): void {
    if (!this.isCardDragging()) return;
    event.preventDefault();
    const dx = event.clientX - this.cardDragStartX;
    const dy = event.clientY - this.cardDragStartY;
    const maxPan = (this.cardZoom() - 1) * 220;
    const newX = Math.max(-maxPan, Math.min(maxPan, this.cardStartPanX + dx));
    const newY = Math.max(-maxPan, Math.min(maxPan, this.cardStartPanY + dy));
    this.cardPan.set({ x: newX, y: newY });
  }

  onCardMouseUp(): void {
    this.isCardDragging.set(false);
  }

  onCardDoubleClick(e: MouseEvent): void {
    e.preventDefault();
    if (this.cardZoom() > 1) {
      this.resetCardZoom();
    } else {
      this.cardZoom.set(2);
    }
  }

  // Modal Zoom Controls
  zoomInModal(e?: Event): void {
    if (e) e.stopPropagation();
    this.modalZoom.update(z => Math.min(5, +(z + 0.25).toFixed(2)));
  }

  zoomOutModal(e?: Event): void {
    if (e) e.stopPropagation();
    this.modalZoom.update(z => {
      const next = Math.max(1, +(z - 0.25).toFixed(2));
      if (next === 1) {
        this.modalPan.set({ x: 0, y: 0 });
      }
      return next;
    });
  }

  resetModalZoom(e?: Event): void {
    if (e) e.stopPropagation();
    this.modalZoom.set(1);
    this.modalPan.set({ x: 0, y: 0 });
  }

  onModalWheel(event: WheelEvent): void {
    event.preventDefault();
    const delta = event.deltaY < 0 ? 0.2 : -0.2;
    const current = this.modalZoom();
    const newZoom = Math.max(1, Math.min(5, +(current + delta).toFixed(2)));
    this.modalZoom.set(newZoom);
    if (newZoom === 1) {
      this.modalPan.set({ x: 0, y: 0 });
    }
  }

  onModalMouseDown(event: MouseEvent): void {
    if (this.modalZoom() <= 1) return;
    event.preventDefault();
    this.isModalDragging.set(true);
    this.modalDragStartX = event.clientX;
    this.modalDragStartY = event.clientY;
    this.modalStartPanX = this.modalPan().x;
    this.modalStartPanY = this.modalPan().y;
  }

  onModalMouseMove(event: MouseEvent): void {
    if (!this.isModalDragging()) return;
    event.preventDefault();
    const dx = event.clientX - this.modalDragStartX;
    const dy = event.clientY - this.modalDragStartY;
    const maxPan = (this.modalZoom() - 1) * 350;
    const newX = Math.max(-maxPan, Math.min(maxPan, this.modalStartPanX + dx));
    const newY = Math.max(-maxPan, Math.min(maxPan, this.modalStartPanY + dy));
    this.modalPan.set({ x: newX, y: newY });
  }

  onModalMouseUp(): void {
    this.isModalDragging.set(false);
  }

  openImageModal(): void {
    this.resetModalZoom();
    this.isImageModalOpen.set(true);
    if (this.viewMode() === 'interactive') {
      setTimeout(() => {
        this.initModalMap();
      }, 150);
    }
  }

  closeImageModal(): void {
    this.isImageModalOpen.set(false);
    this.resetModalZoom();
    this.destroyMap('modal');
    if (this.viewMode() === 'interactive') {
      setTimeout(() => this.ensureMapHealthy('card'), 80);
    }
  }

  downloadImage(): void {
    const img = this.satelliteImage();
    if (!img || !img.imageDataUrl) return;

    const ext = img.contentType === 'image/jpeg' ? 'jpg' : 'png';
    const link = document.createElement('a');
    link.href = img.imageDataUrl;
    link.download = `${this.selectedSiteId()}_sentinel2_${new Date().toISOString().slice(0, 10)}.${ext}`;
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
  }

  formatRawNo2(val: number | null | undefined): string {
    if (val === null || val === undefined) return 'N/A';
    return Number(val).toExponential(3);
  }

  formatMicromol(val: number | null | undefined): string {
    if (val === null || val === undefined) return '—';
    return val.toFixed(2);
  }

  formatSignedPercent(val: number | null | undefined): string {
    if (val === null || val === undefined) return 'N/A';
    const sign = val >= 0 ? '+' : '';
    return `${sign}${val.toFixed(1)}%`;
  }

  formatMmol(val: number | null | undefined): string {
    if (val === null || val === undefined) return '—';
    return val.toFixed(1);
  }

  getSignalBadgeClass(level?: string | null): string {
    switch (level) {
      case 'High': return 'signal-high';
      case 'Low': return 'signal-low';
      case 'Normal': return 'signal-normal';
      default: return 'signal-neutral';
    }
  }

  toggleMethodologyPopover(): void {
    this.isMethodologyOpen.update(v => !v);
  }
}
