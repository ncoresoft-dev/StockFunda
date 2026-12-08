import { Component, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HeaderComponent } from '../header/header.component';
import { MarketNewsComponent } from '../market-news/market-news.component';
import { TranscriptsCallsComponent } from '../transcripts-calls/transcripts-calls.component';

export type NewsHubTab = 'news' | 'transcripts';

@Component({
  selector: 'app-news-page',
  standalone: true,
  imports: [CommonModule, HeaderComponent, MarketNewsComponent, TranscriptsCallsComponent],
  templateUrl: './news-page.component.html',
  styleUrls: ['./news-page.component.css']
})
export class NewsPageComponent {
  activeTab = signal<NewsHubTab>('news');

  setActiveTab(tab: NewsHubTab): void {
    this.activeTab.set(tab);
  }
}
