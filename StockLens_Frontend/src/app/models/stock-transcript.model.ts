export interface StockTranscriptItem {
  id: number;
  seqId: string;
  symbol: string;
  companyName: string;
  quarterLabel?: string | null;
  subject?: string | null;
  details?: string | null;
  pdfUrl: string;
  fileSize?: string | null;
  broadcastDateTime?: string | null;
  disseminationTime?: string | null;
}

export interface StockTranscriptListResponse {
  symbol: string;
  source: string;
  count: number;
  transcripts: StockTranscriptItem[];
}

export interface StockTranscriptSyncSymbolResult {
  symbol: string;
  status: string;
  totalAnnouncementsFetched: number;
  transcriptsMatched: number;
  newlySaved: number;
  error?: string | null;
}

export interface StockTranscriptSyncResponse {
  syncedSymbols: number;
  fromDate: string;
  toDate: string;
  results: StockTranscriptSyncSymbolResult[];
}

export interface TrackedTranscriptCompany {
  label: string;
  symbol: string;
  displayName: string;
}

export const TRACKED_TRANSCRIPT_COMPANIES: TrackedTranscriptCompany[] = [
  { label: 'HDFC', symbol: 'HDFCBANK', displayName: 'HDFC Bank' },
  { label: 'Wipro', symbol: 'WIPRO', displayName: 'Wipro' },
  { label: 'Morepen', symbol: 'MOREPENLAB', displayName: 'Morepen Labs.' },
  { label: 'SunPharma', symbol: 'SUNPHARMA', displayName: 'Sun Pharma' },
  { label: 'Reliance', symbol: 'RELIANCE', displayName: 'Reliance Industries' },
  { label: 'L&T', symbol: 'LT', displayName: 'Larsen & Toubro' },
  { label: 'TataMotors', symbol: 'TMCV', displayName: 'Tata Motors' }
];
