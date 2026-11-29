import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { AutDelayComponent } from './aut-delay.component';

describe('AutDelayComponent', () => {
  let component: AutDelayComponent;
  let fixture: ComponentFixture<AutDelayComponent>;

  beforeEach(async () => {
    await configureAppTestBed();

    fixture = TestBed.createComponent(AutDelayComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
