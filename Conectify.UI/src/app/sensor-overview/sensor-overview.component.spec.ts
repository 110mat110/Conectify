import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { SensorOverviewComponent } from './sensor-overview.component';

describe('SensorOverviewComponent', () => {
  let component: SensorOverviewComponent;
  let fixture: ComponentFixture<SensorOverviewComponent>;

  beforeEach(async () => {
    await configureAppTestBed();
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(SensorOverviewComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
