import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { AutUserInputComponent } from './aut-user-input.component';

describe('AutUserInputComponent', () => {
  let component: AutUserInputComponent;
  let fixture: ComponentFixture<AutUserInputComponent>;

  beforeEach(async () => {
    await configureAppTestBed();
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(AutUserInputComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
