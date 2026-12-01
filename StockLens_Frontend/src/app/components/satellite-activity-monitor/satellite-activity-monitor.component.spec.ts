import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideHighcharts } from 'highcharts-angular';
import * as Highcharts from 'highcharts';
import { Subject, of, throwError } from 'rxjs';
import { vi } from 'vitest';
import { SatelliteActivityMonitorComponent } from './satellite-activity-monitor.component';
import { SATELLITE_CHART_TIMEOUT_MS, SatelliteDataService } from '../../services/satellite-data.service';
import {
  FurnaceHeatSeries,
  IndustrialSite,
  MonthlyNo2Series,
  SatelliteDetectionResponse,
  SatelliteImage
} from '../../models/satellite-activity.model';

describe('SatelliteActivityMonitorComponent (Loading States, Sector UI & FurnaceHeat)', () => {
  let fixture: ComponentFixture<SatelliteActivityMonitorComponent>;
  let component: SatelliteActivityMonitorComponent;

  let no2SubjectsBySite: Record<string, Subject<MonthlyNo2Series>>;
  let heatSubjectsBySite: Record<string, Subject<FurnaceHeatSeries>>;
  let mockService: {
    getSites: ReturnType<typeof vi.fn>;
    getImage: ReturnType<typeof vi.fn>;
    getDetection: ReturnType<typeof vi.fn>;
    getNo2Series: ReturnType<typeof vi.fn>;
    getFurnaceHeatSeries: ReturnType<typeof vi.fn>;
    getSyncStatus: ReturnType<typeof vi.fn>;
    startSiteSync: ReturnType<typeof vi.fn>;
  };

  const sitesFixture: IndustrialSite[] = [
    {
      id: 'reliance-jamnagar',
      name: 'Reliance Jamnagar Refinery',
      companySymbol: 'RELIANCE',
      sector: 'Oil & Gas',
      secondarySignal: 'None',
      description: 'Jamnagar complex',
      boundingBox: [69.82, 22.3, 69.91, 22.39],
      imageDaysBack: 90,
      maxCloudCoverage: 20
    },
    {
      id: 'ioc-panipat',
      name: 'IOCL Panipat Refinery',
      companySymbol: 'IOC',
      sector: 'Oil & Gas',
      secondarySignal: 'None',
      description: 'Panipat complex',
      boundingBox: [76.85, 29.455, 76.9, 29.5],
      imageDaysBack: 90,
      maxCloudCoverage: 20
    },
    {
      id: 'tata-steel-kalinganagar',
      name: 'Tata Steel Kalinganagar',
      companySymbol: 'TATASTEEL',
      sector: 'Steel/Metals',
      secondarySignal: 'FurnaceHeat',
      description: 'Integrated steelworks',
      boundingBox: [85.955, 20.965, 86.025, 21.025],
      plantCoreBoundingBox: [85.992, 20.968, 86.022, 21.002],
      imageDaysBack: 90,
      maxCloudCoverage: 20
    }
  ];

  const makeImage = (siteId: string): SatelliteImage => ({
    siteId,
    siteName: siteId,
    imageDataUrl: 'data:image/jpeg;base64,AAAA',
    contentType: 'image/jpeg',
    acquiredFrom: 'Optical',
    acquiredTo: 'Composite',
    cloudCoverage: 0,
    boundingBox: [69.82, 22.3, 69.91, 22.39],
    width: 1024,
    height: 1024,
    fetchedAtUtc: '2026-11-27T00:00:00Z'
  });

  const makeDetection = (siteId: string): SatelliteDetectionResponse => ({
    siteId,
    source: 'RoboflowVision',
    summary: `Detected 1 oil storage tank at ${siteId}.`,
    totalTanks: 1,
    totalBuildings: 0,
    totalUnits: 0,
    objects: [
      { id: 't1', label: 'Tank 001', category: 'tank', confidence: 0.95, x: 10, y: 10, width: 5, height: 5 }
    ],
    analyzedAtUtc: '2026-11-27T00:00:00Z'
  });

  const makeSeries = (siteId: string, withPoints: boolean): MonthlyNo2Series => ({
    siteId,
    siteName: siteId,
    companySymbol: siteId === 'ioc-panipat' ? 'IOC' : siteId === 'tata-steel-kalinganagar' ? 'TATASTEEL' : 'RELIANCE',
    sector: siteId === 'tata-steel-kalinganagar' ? 'Steel/Metals' : 'Oil & Gas',
    boundingBox: [69.82, 22.3, 69.91, 22.39],
    usesBackgroundSubtraction: true,
    minValidDaysPerMonth: 8,
    unit: 'mol/m²',
    displayUnit: 'µmol/m²',
    totalMonths: withPoints ? 1 : 0,
    validMonths: withPoints ? 1 : 0,
    syncStatus: { siteId, state: 'Ready', monthsDone: 24, monthsTotal: 24 },
    activitySignal: {
      level: withPoints ? 'Similar' : 'InsufficientData',
      label: withPoints ? 'Similar to last year' : 'Not enough reliable data to compare',
      summary: 'Dec-Feb about the same',
      basedOnMonthsText: withPoints ? 'Based on 3 months' : 'Based on 0 months',
      comparedMonthsCount: withPoints ? 3 : 0,
      dataSource: 'DatabaseCache'
    },
    points: withPoints
      ? [
        {
          month: '2026-10',
          monthLabel: 'Oct 2026',
          fromDate: '2026-10-01T00:00:00Z',
          toDate: '2026-11-01T00:00:00Z',
          meanNo2: 0.0001,
          meanNo2Micromol: 100,
          controlNo2Micromol: 40,
          siteSignalMicromol: 60,
          validDaysCount: 14,
          controlValidDaysCount: 14,
          sampleCount: 14,
          hasValidData: true,
          isMonsoonCloudGap: false,
          isUnreliable: false,
          status: 'Valid',
          lastYearMonth: '2025-10',
          lastYearMonthLabel: 'Oct 2025',
          lastYearMeanNo2Micromol: 95,
          lastYearControlNo2Micromol: 37,
          lastYearSiteSignalMicromol: 58,
          lastYearValidDaysCount: 14,
          lastYearControlValidDaysCount: 14,
          lastYearHasValidData: true,
          lastYearIsUnreliable: false,
          diffPercent: 3.4
        }
      ]
      : [],
    fetchedAtUtc: '2026-11-27T00:00:00Z'
  });

  const makeHeatSeries = (siteId: string): FurnaceHeatSeries => ({
    siteId,
    siteName: 'Tata Steel Kalinganagar',
    companySymbol: 'TATASTEEL',
    sector: 'Steel/Metals',
    secondarySignal: 'FurnaceHeat',
    plantCoreBoundingBox: [85.992, 20.968, 86.022, 21.002],
    minValidPixelRatio: 0.5,
    b12Threshold: 0.5,
    medianMultiplier: 1.5,
    pairedValidMonths: 3,
    totalMonths: 2,
    validMonths: 1,
    activitySignal: {
      level: 'Higher',
      sector: 'Steel/Metals',
      label: 'Higher than last year',
      summary: 'Avg 40.0 hot pixels/mo vs 20.0 a year earlier (+100.0%).',
      basedOnMonthsText: 'Based on 3 months',
      comparedMonthsCount: 3,
      dataSource: 'DatabaseCache'
    },
    points: [
      {
        month: '2026-07',
        monthLabel: 'Jul 2026',
        fromDate: '2026-07-01T00:00:00Z',
        toDate: '2026-08-01T00:00:00Z',
        hotPixelCount: 5,
        validPixelRatio: 0.32,
        validPixelPercent: 32,
        meanHotPixelB12: null,
        hasValidData: false,
        isMonsoonCloudGap: false,
        isUnreliable: true,
        status: 'No data (32% valid pixels < 50%)',
        lastYearMonth: '2025-07',
        lastYearMonthLabel: 'Jul 2025',
        lastYearHotPixelCount: 4,
        lastYearValidPixelRatio: 0.4,
        lastYearValidPixelPercent: 40,
        lastYearHasValidData: false,
        lastYearIsUnreliable: true,
        diffPercent: null
      },
      {
        month: '2026-10',
        monthLabel: 'Oct 2026',
        fromDate: '2026-10-01T00:00:00Z',
        toDate: '2026-11-01T00:00:00Z',
        hotPixelCount: 40,
        validPixelRatio: 0.88,
        validPixelPercent: 88,
        meanHotPixelB12: 0.68,
        hasValidData: true,
        isMonsoonCloudGap: false,
        isUnreliable: false,
        status: 'Valid',
        lastYearMonth: '2025-10',
        lastYearMonthLabel: 'Oct 2025',
        lastYearHotPixelCount: 20,
        lastYearValidPixelRatio: 0.91,
        lastYearValidPixelPercent: 91,
        lastYearHasValidData: true,
        lastYearIsUnreliable: false,
        diffPercent: 100
      }
    ],
    fetchedAtUtc: '2026-11-27T00:00:00Z'
  });

  beforeEach(async () => {
    vi.useFakeTimers();
    no2SubjectsBySite = {};
    heatSubjectsBySite = {};

    mockService = {
      getSites: vi.fn(() => of(sitesFixture)),
      getImage: vi.fn((siteId?: string) => of(makeImage(siteId || 'reliance-jamnagar'))),
      getDetection: vi.fn((siteId?: string) => of(makeDetection(siteId || 'reliance-jamnagar'))),
      getNo2Series: vi.fn((siteId?: string) => {
        const key = (siteId || 'reliance-jamnagar').toLowerCase();
        if (!no2SubjectsBySite[key]) {
          no2SubjectsBySite[key] = new Subject<MonthlyNo2Series>();
        }
        return no2SubjectsBySite[key].asObservable();
      }),
      getFurnaceHeatSeries: vi.fn((siteId?: string) => {
        const key = (siteId || 'tata-steel-kalinganagar').toLowerCase();
        if (!heatSubjectsBySite[key]) {
          heatSubjectsBySite[key] = new Subject<FurnaceHeatSeries>();
        }
        return heatSubjectsBySite[key].asObservable();
      }),
      getSyncStatus: vi.fn((siteId: string) =>
        of({ siteId, state: 'Ready', monthsDone: 24, monthsTotal: 24 })
      ),
      startSiteSync: vi.fn((siteId: string) =>
        of({ siteId, state: 'Syncing', monthsDone: 0, monthsTotal: 24 })
      )
    };

    await TestBed.configureTestingModule({
      imports: [SatelliteActivityMonitorComponent],
      providers: [
        provideRouter([]),
        provideHighcharts({ instance: async () => Highcharts }),
        { provide: SatelliteDataService, useValue: mockService }
      ]
    }).compileComponents();

    fixture = TestBed.createComponent(SatelliteActivityMonitorComponent);
    component = fixture.componentInstance;
    component.viewMode.set('static');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
  });

  it('configures at least a 15-minute Angular HTTP timeout for NO2 series', () => {
    expect(SATELLITE_CHART_TIMEOUT_MS).toBeGreaterThanOrEqual(15 * 60 * 1000);
  });

  it('shows independent chart loading skeleton with elapsed seconds while NO2 request is pending and map/detections already loaded', () => {
    fixture.detectChanges();

    expect(component.satelliteImage()).not.toBeNull();
    expect(component.detection()).not.toBeNull();
    expect(component.chartState()).toBe('loading');

    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain(
      'Fetching satellite data for Reliance Jamnagar Refinery. First time for a new company can take a few minutes.'
    );
    expect(el.textContent).toContain('0s');
    expect(el.textContent).not.toContain('No data available for this site');

    const tabs = Array.from(el.querySelectorAll('.facility-tab-btn')) as HTMLButtonElement[];
    expect(tabs.length).toBeGreaterThan(1);
    expect(tabs.every(t => !t.disabled)).toBe(true);

    vi.advanceTimersByTime(4000);
    fixture.detectChanges();
    expect(component.chartElapsedSeconds()).toBe(4);
    expect(el.textContent).toContain('4s');
    expect(el.textContent).not.toContain('No data available for this site');
  });

  it('shows "No data available for this site" ONLY after response arrives with an empty series', () => {
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('No data available for this site');

    no2SubjectsBySite['reliance-jamnagar'].next(makeSeries('reliance-jamnagar', false));
    no2SubjectsBySite['reliance-jamnagar'].complete();
    fixture.detectChanges();

    expect(component.chartState()).toBe('empty');
    expect(fixture.nativeElement.textContent).toContain('No data available for this site');
  });

  it('clears previous data, cancels in-flight request via switchMap, and ignores stale responses on site change', () => {
    fixture.detectChanges();

    no2SubjectsBySite['reliance-jamnagar'].next(makeSeries('reliance-jamnagar', true));
    fixture.detectChanges();
    expect(component.chartState()).toBe('ready');

    const staleStream = new Subject<MonthlyNo2Series>();
    no2SubjectsBySite['reliance-jamnagar'] = staleStream;

    component.triggerChartLoad('reliance-jamnagar', false);
    fixture.detectChanges();
    expect(staleStream.observed).toBe(true);

    component.onSiteChange('ioc-panipat');
    fixture.detectChanges();

    expect(component.chartState()).toBe('loading');
    expect(component.no2Series()).toBeNull();
    expect(component.detection()?.siteId).toBe('ioc-panipat');
    expect(component.satelliteImage()?.siteId).toBe('ioc-panipat');
    expect(staleStream.observed).toBe(false);

    staleStream.next(makeSeries('reliance-jamnagar', true));
    no2SubjectsBySite['ioc-panipat'].next(makeSeries('reliance-jamnagar', true));
    fixture.detectChanges();
    expect(component.no2Series()).toBeNull();
    expect(component.chartState()).toBe('loading');

    no2SubjectsBySite['ioc-panipat'].next(makeSeries('ioc-panipat', true));
    fixture.detectChanges();
    expect(component.chartState()).toBe('ready');
    expect(component.no2Series()?.siteId).toBe('ioc-panipat');
  });

  it('shows error state with Retry button instead of "No data" when request fails or times out', () => {
    mockService.getNo2Series.mockImplementationOnce(() =>
      throwError(() => ({ name: 'TimeoutError', message: 'Timeout has occurred' }))
    );

    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(component.chartState()).toBe('error');
    expect(el.textContent).toContain('Request timed out after 15 minutes');
    expect(el.textContent).not.toContain('No data available for this site');

    const retryBtn = el.querySelector('.chart-error-box .btn-retry-sync') as HTMLButtonElement;
    expect(retryBtn.textContent?.trim()).toBe('Retry');
    retryBtn.click();
    fixture.detectChanges();
    expect(component.chartState()).toBe('loading');
    expect(mockService.getNo2Series).toHaveBeenCalledTimes(2);
  });

  it('hides tank detection labels/toggle and renders NO2 | Furnace heat toggle for Steel/Metals sites with independent loading state', () => {
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    // Oil & Gas default site: shows tank badge & detections toggle, NO secondary toggle
    expect(el.querySelector('.btn-detection-toggle')).not.toBeNull();
    expect(el.querySelector('.signal-toggle-bar')).toBeNull();
    expect(el.textContent).toContain('Tanks (1)');

    // Switch to Steel/Metals site (Tata Steel Kalinganagar)
    mockService.getDetection.mockClear();
    component.onSiteChange('tata-steel-kalinganagar');
    no2SubjectsBySite['tata-steel-kalinganagar'].next(makeSeries('tata-steel-kalinganagar', true));
    fixture.detectChanges();

    // Detection toggle & tank counts must be hidden, with sector-aware notice instead
    expect(mockService.getDetection).not.toHaveBeenCalled();
    expect(el.querySelector('.btn-detection-toggle')).toBeNull();
    expect(el.textContent).not.toContain('oil storage tanks');
    expect(el.textContent).toContain('Object detection not available for this sector');

    // Toggle for "NO₂ | Furnace heat (experimental)" must appear above the chart
    const signalToggle = el.querySelector('.signal-toggle-bar');
    expect(signalToggle).not.toBeNull();
    expect(signalToggle!.textContent).toContain('NO₂');
    expect(signalToggle!.textContent).toContain('Furnace heat');
    expect(signalToggle!.textContent).toContain('Experimental');

    // Click Furnace heat tab -> shows "Fetching furnace heat data..." while pending (NEVER "No data")
    component.selectSignalTab('furnaceHeat');
    fixture.detectChanges();
    expect(component.heatState()).toBe('loading');
    expect(el.textContent).toContain('Fetching furnace heat data...');
    expect(el.textContent).not.toContain('No data available for this site');

    // Emit furnace heat overlay series -> renders summary card, caveat, and Y-axis label config
    heatSubjectsBySite['tata-steel-kalinganagar'].next(makeHeatSeries('tata-steel-kalinganagar'));
    fixture.detectChanges();

    expect(component.heatState()).toBe('ready');
    expect(el.textContent).toContain('Higher than last year');
    expect(el.textContent).toContain('Based on 3 months');
    expect(el.textContent).toContain('Counts very bright SWIR pixels inside the plant area. Not a direct measure of production.');
    expect((component.heatChartOptions.yAxis as Highcharts.YAxisOptions)?.title?.text).toBe('Hot pixels in plant area (count)');
  });

  it('displays real API µmol/m² site and control values in the Monthly NO₂ Overlay Log grid', () => {
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const tableText = el.querySelector('.satellite-data-table')?.textContent || '';

    expect(tableText).toContain('60.00');
    expect(tableText).toContain('Site: 100.00 µmol/m²');
    expect(tableText).toContain('Control: 40.00 µmol/m²');
    expect(tableText).toContain('58.00');
    expect(tableText).toContain('Site: 95.00 µmol/m²');
    expect(tableText).toContain('Control: 37.00 µmol/m²');
  });

  it('reconciles selectedSiteId to the resolved site when the default/query site is absent from sitesList', () => {
    mockService.getSites.mockReturnValueOnce(of([
      {
        id: 'ioc-panipat',
        name: 'IOCL Panipat Refinery',
        companySymbol: 'IOC',
        sector: 'Oil & Gas',
        secondarySignal: 'None',
        description: 'Panipat refinery',
        boundingBox: [76.8, 29.4, 76.9, 29.5],
        imageDaysBack: 90,
        maxCloudCoverage: 20
      }
    ]));

    fixture.detectChanges();
    expect(component.selectedSiteId()).toBe('ioc-panipat');
    expect(mockService.getNo2Series).toHaveBeenCalledWith('ioc-panipat', 24, false);

    no2SubjectsBySite['ioc-panipat'].next(makeSeries('ioc-panipat', true));
    fixture.detectChanges();

    expect(component.chartState()).toBe('ready');
    expect(component.no2Series()?.siteId).toBe('ioc-panipat');
  });
});
