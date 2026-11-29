import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { AppsOverviewComponent } from './apps-overview.component';

describe('AppsOverviewComponent', () => {
  let component: AppsOverviewComponent;
  let fixture: ComponentFixture<AppsOverviewComponent>;

  beforeEach(async () => {
    await configureAppTestBed();

    fixture = TestBed.createComponent(AppsOverviewComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
