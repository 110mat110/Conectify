import { Component, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { Location } from '@angular/common';
import { Router } from '@angular/router';
import { CookieService } from 'ngx-cookie-service';
import { WebsocketService } from './websocket.service';
import { BEFetcherService } from './befetcher.service';

const ANONYMOUS = "anonymous";

@Component({
    selector: 'app-root',
    templateUrl: './app.component.html',
    styleUrls: ['./app.component.css'],
    // No own WebsocketService: the root one is shared by every page and dialog, so there is one connection.
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class AppComponent implements OnInit {
  username: string = ANONYMOUS;
  showDashboard: boolean = false;
  isLoggedIn: boolean = false;
  // The page the app was opened on (a bookmark, a refresh), shown once the user is known instead of the start page.
  private requestedPath?: string;

  constructor(private websocketService: WebsocketService, private befetcher: BEFetcherService, private cookieService: CookieService,
    private router: Router, private location: Location) {
  }

  ngOnInit() {
    const path = this.location.path();
    if (path && path !== '/loading') {
      this.requestedPath = path;
    }
    // Pages need the user id (the websocket, the dashboards) - wait for it on the loading page.
    this.router.navigate(['/loading']);

    const token = this.cookieService.get('userToken');
    if (token) {
      this.username = token;
    }

    this.initialize();
  }

  private initialize() {
    this.isLoggedIn = this.username != ANONYMOUS;
    this.showDashboard = this.isLoggedIn;
    this.befetcher.getUserId(this.username).subscribe({
      next: id => {
        this.befetcher.register(id, this.username);
        this.websocketService.SetId(id);
        this.websocketService.Connect();
        this.openStartPage();
      },
      // The server is not reachable - still leave the loading page, the pages report what they cannot load.
      error: () => this.openStartPage(),
    });
  }

  private openStartPage() {
    const path = this.requestedPath;
    this.requestedPath = undefined;
    if (path) {
      this.router.navigateByUrl(path);
    } else {
      this.router.navigate([this.isLoggedIn ? '/dashboard' : '/actuators']);
    }
  }

  login() {
    this.cookieService.set('userToken', this.username, 365);
    this.initialize();
  }

  logout() {
    this.cookieService.delete('userToken');
    this.username = ANONYMOUS;
    this.initialize();
  }
}
