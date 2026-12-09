import { TestBed } from '@angular/core/testing';

import { AdressesService } from './adresses.service';
import { environment } from 'src/environments/environment';

describe('AdressesService', () => {
  let service: AdressesService;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(AdressesService);
  });

  it('should be created', () => {
    expect(service).toBeTruthy();
  });

  describe('resolveServerLink', () => {
    // Karma serves the page from localhost, so the host comes from environment.serverUrl.
    const host = new URL(environment.serverUrl).hostname;

    it('replaces <server> and adds http:// when the link has no scheme', () => {
      expect(AdressesService.resolveServerLink('<server>:5010/api')).toBe('http://' + host + ':5010/api');
    });

    it('keeps an explicit scheme', () => {
      expect(AdressesService.resolveServerLink('https://<server>:5010/')).toBe('https://' + host + ':5010/');
    });

    it('replaces every placeholder, case insensitive', () => {
      expect(AdressesService.resolveServerLink(' <SERVER>:80/?next=<server> ')).toBe('http://' + host + ':80/?next=' + host);
    });

    it('leaves a link without placeholder alone', () => {
      expect(AdressesService.resolveServerLink('http://192.168.1.20/')).toBe('http://192.168.1.20/');
    });
  });
});
