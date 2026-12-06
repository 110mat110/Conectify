import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';

import { BefetchAutomatizationService } from './befetch-automatization.service';
import { RuleProviderService } from './rule-provider.service';

describe('RuleProviderService', () => {
  let service: RuleProviderService;
  let serviceRuns: boolean;

  beforeEach(() => {
    serviceRuns = true;

    const be = {
      getAllRules: () => serviceRuns
        ? of([])
        : throwError(() => new HttpErrorResponse({ status: 0, url: 'http://localhost:5021/api/rule/all' })),
      getAllFunctions: () => of([]),
      GetAllConnections: () => of([]),
      GetAllBehaviours: () => of([]),
      getOutputValues: () => of([]),
    };

    TestBed.configureTestingModule({
      providers: [{ provide: BefetchAutomatizationService, useValue: be }],
    });
    service = TestBed.inject(RuleProviderService);
  });

  it('should be created', () => {
    expect(service).toBeTruthy();
  });

  it('tells that the service does not answer instead of showing an empty board', () => {
    serviceRuns = false;

    service.Reload();

    expect(service.isLoaded).toBeFalse();
    expect(service.isLoading).toBeFalse();
    expect(service.loadError).toContain('does not answer');
    expect(service.loadError).toContain('http://localhost:5021/api/rule/all');
  });

  it('loads the board on a retry once the service answers again', () => {
    serviceRuns = false;
    service.Reload();

    serviceRuns = true;
    service.Reload();

    expect(service.isLoaded).toBeTrue();
    expect(service.loadError).toBeUndefined();
  });
});
