import { Routes } from '@angular/router';
import { HomeDashboardComponent } from './components/home-dashboard/home-dashboard.component';
import { Nifty50LandingComponent } from './components/nifty50-landing/nifty50-landing.component';
import { StockDashboardComponent } from './components/stock-dashboard/stock-dashboard.component';

export const routes: Routes = [
  {
    path: '',
    component: HomeDashboardComponent,
    title: 'StockLens — Market Intelligence'
  },
  {
    path: 'nifty50',
    component: Nifty50LandingComponent,
    title: 'StockLens — NIFTY 50'
  },
  {
    path: 'nifty-50',
    redirectTo: 'nifty50',
    pathMatch: 'full'
  },
  {
    path: 'watchlist',
    redirectTo: 'nifty50',
    pathMatch: 'full'
  },
  {
    path: 'stock/:symbol',
    component: StockDashboardComponent,
    title: 'Stock Details — StockLens'
  },
  {
    path: 'compare',
    loadComponent: () => import('./components/stock-comparison/stock-comparison.component').then(m => m.StockComparisonComponent),
    title: 'Stock Comparison Matrix — StockLens'
  },
  {
    path: 'sectors',
    loadComponent: () => import('./components/sector-analysis/sector-analysis.component').then(m => m.SectorAnalysisComponent),
    title: 'Sector Analysis & Heatmap — StockLens'
  },
  {
    path: 'news',
    loadComponent: () => import('./components/news-page/news-page.component').then(m => m.NewsPageComponent),
    title: 'News Hub — Market & Company News — StockLens'
  },
  {
    path: 'annual-reports',
    loadComponent: () => import('./components/annual-reports-list/annual-reports-list.component').then(m => m.AnnualReportsListComponent),
    title: 'Companies with Annual Reports — StockLens'
  },
  {
    path: 'transcripts-calls',
    loadComponent: () => import('./components/transcripts-calls/transcripts-calls.component').then(m => m.TranscriptsCallsComponent),
    title: 'Transcripts Calls — StockLens'
  },
  {
    path: 'satellite-monitor',
    loadComponent: () => import('./components/satellite-activity-monitor/satellite-activity-monitor.component').then(m => m.SatelliteActivityMonitorComponent),
    title: 'Satellite Activity Monitor — StockLens'
  },
  {
    path: 'satellite',
    redirectTo: 'satellite-monitor',
    pathMatch: 'full'
  },
  {
    path: 'admin',
    redirectTo: 'annual-reports',
    pathMatch: 'full'
  },
  {
    path: 'stock',
    redirectTo: 'stock/RELIANCE',
    pathMatch: 'full'
  },
  {
    path: '**',
    redirectTo: ''
  }
];
