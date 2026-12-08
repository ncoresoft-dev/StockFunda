export interface IndustrialSite {
  id: string;
  name: string;
  companySymbol: string;
  sector?: string;
  description: string;
  boundingBox: number[];
  plantCoreBoundingBox?: number[] | null;
  controlBoundingBox?: number[] | null;
  portCode?: string | null;
  maritimeZoneBoundingBox?: number[] | null;
  secondarySignal?: 'None' | 'FurnaceHeat' | string;
  centerLon?: number | null;
  centerLat?: number | null;
  zoom?: number | null;
  imageDaysBack: number;
  maxCloudCoverage: number;
}

export interface SatelliteImage {
  siteId: string;
  siteName: string;
  imageDataUrl: string;
  contentType: string;
  sensorType?: string;
  acquiredFrom: string;
  acquiredTo: string;
  cloudCoverage: number;
  boundingBox: number[];
  width: number;
  height: number;
  fetchedAtUtc: string;
}

export interface SatelliteSeriesProgress {
  seriesKey: string;
  label: string;
  monthsDone: number;
  monthsTotal: number;
}

export interface SatelliteSyncStatus {
  siteId: string;
  state: 'Ready' | 'Syncing' | 'Partial' | string;
  monthsDone: number;
  monthsTotal: number;
  elapsedMs?: number | null;
  copernicusCalls?: number | null;
  estimatedProcessingUnits?: number | null;
  lastError?: string | null;
  startedAtUtc?: string | null;
  completedAtUtc?: string | null;
  seriesProgress?: SatelliteSeriesProgress[];
}

export interface MonthlyNo2Point {
  month: string;
  monthLabel: string;
  fromDate: string;
  toDate: string;
  meanNo2: number | null;
  meanNo2Micromol: number | null;
  controlNo2Micromol?: number | null;
  siteSignalMicromol?: number | null;
  validDaysCount: number;
  controlValidDaysCount: number;
  sampleCount: number;
  hasValidData: boolean;
  isMonsoonCloudGap: boolean;
  isUnreliable: boolean;
  unreliableReason?: string | null;
  status: string;
  isMonthClosed?: boolean;
  fetchedAtUtc?: string | null;

  lastYearMonth?: string | null;
  lastYearMonthLabel?: string | null;
  lastYearMeanNo2Micromol?: number | null;
  lastYearControlNo2Micromol?: number | null;
  lastYearSiteSignalMicromol?: number | null;
  lastYearValidDaysCount: number;
  lastYearControlValidDaysCount: number;
  lastYearHasValidData: boolean;
  lastYearIsUnreliable: boolean;
  lastYearUnreliableReason?: string | null;

  diffPercent?: number | null;
}

export interface PlantActivitySignal {
  level: 'Higher' | 'Similar' | 'Lower' | 'InsufficientData' | 'Unavailable' | string;
  sector?: string;
  label: string;
  summary: string;
  basedOnMonthsText: string;
  comparedMonthsCount: number;
  avgThisYearMicromol?: number | null;
  avgLastYearMicromol?: number | null;
  diffPercent?: number | null;
  dataSource: string;
}

export interface MonthlyNo2Series {
  siteId: string;
  siteName: string;
  companySymbol: string;
  sector?: string;
  boundingBox: number[];
  controlBoundingBox?: number[] | null;
  usesBackgroundSubtraction?: boolean;
  minValidDaysPerMonth?: number;
  controlP90Micromol?: number | null;
  pairedReliableMonths?: number;
  unit: string;
  displayUnit: string;
  totalMonths: number;
  validMonths: number;
  syncStatus?: SatelliteSyncStatus | null;
  activitySignal?: PlantActivitySignal | null;
  points: MonthlyNo2Point[];
  fetchedAtUtc: string;
}

export interface MonthlyFurnaceHeatPoint {
  month: string;
  monthLabel: string;
  fromDate: string;
  toDate: string;
  hotPixelCount?: number | null;
  controlHotPixelCount?: number | null;
  usableDateCount?: number;
  controlUsableDateCount?: number;
  validPixelRatio?: number | null;
  validPixelPercent?: number | null;
  meanHotPixelB12?: number | null;
  hasValidData: boolean;
  isMonsoonCloudGap: boolean;
  isUnreliable: boolean;
  unreliableReason?: string | null;
  status: string;

  lastYearMonth?: string | null;
  lastYearMonthLabel?: string | null;
  lastYearHotPixelCount?: number | null;
  lastYearControlHotPixelCount?: number | null;
  lastYearUsableDateCount?: number;
  lastYearValidPixelRatio?: number | null;
  lastYearValidPixelPercent?: number | null;
  lastYearMeanHotPixelB12?: number | null;
  lastYearHasValidData: boolean;
  lastYearIsUnreliable: boolean;
  diffPercent?: number | null;
}

export interface FurnaceHeatSeries {
  siteId: string;
  siteName: string;
  companySymbol: string;
  sector?: string;
  secondarySignal?: string;
  plantCoreBoundingBox?: number[];
  heatControlBoundingBox?: number[] | null;
  minValidPixelRatio?: number;
  b12Threshold?: number;
  medianMultiplier?: number;
  pairedValidMonths?: number;
  totalMonths: number;
  validMonths: number;
  syncStatus?: SatelliteSyncStatus | null;
  activitySignal?: PlantActivitySignal | null;
  points: MonthlyFurnaceHeatPoint[];
  fetchedAtUtc: string;
}

export interface DetectedFacilityObject {
  id: string;
  label: string;
  category: 'tank' | 'unit' | 'building' | 'berth' | 'flare' | string;
  confidence: number;
  x: number;
  y: number;
  width: number;
  height: number;
  description?: string;
}

export interface SatelliteDetectionResponse {
  siteId: string;
  source: string;
  summary: string;
  totalTanks: number;
  totalBuildings: number;
  totalUnits: number;
  objects: DetectedFacilityObject[];
  analyzedAtUtc: string;
}

export interface PortVessel {
  mmsi: string;
  imo: string;
  shipName: string;
  shipType: string;
  flag: string;
  status: string;
  destination: string;
  eta: string;
  arrivalTime: string;
  berthName: string;
  longitude?: number | null;
  latitude?: number | null;
  speedKnots?: number | null;
  course?: number | null;
  heading?: number | null;
  draught?: number | null;
  dwt?: number | null;
  lastUpdatedUtc: string;
}

export interface PortMaritimeTraffic {
  siteId: string;
  siteName: string;
  portName: string;
  portCode: string;
  isConfigured: boolean;
  errorMessage?: string | null;
  totalInbound: number;
  totalBerthed: number;
  totalAnchored: number;
  totalPassing: number;
  expectedArrivals: PortVessel[];
  berthedVessels: PortVessel[];
  anchoredVessels: PortVessel[];
  passingVessels: PortVessel[];
  dailySummaries?: PortDailySummary[];
  fetchedAtUtc: string;
}

export interface PortDailySummary {
  date: string;
  dateLabel: string;
  snapshotsCount: number;
  totalUniqueShips: number;
  arrivedCount: number;
  departedCount: number;
  uniqueBerthed: number;
  uniqueAnchored: number;
  uniqueInbound: number;
  uniquePassing: number;
  lastSnapshotUtc?: string | null;
}
