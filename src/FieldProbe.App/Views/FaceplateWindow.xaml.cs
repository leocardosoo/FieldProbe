using FieldProbe.App.Localization;
using System.Windows;
using FieldProbe.App.Hmi;

namespace FieldProbe.App.Views;

/// <summary>Details window of an HMI element (value, quality, variable and error), like a SCADA faceplate. Read-only.</summary>
public partial class FaceplateWindow : Window
{
    public FaceplateWindow(HmiElementViewModel element)
    {
        InitializeComponent();
        DataContext = element;
        Title = Loc.F("Faceplate.Title", element.Label);
    }
}
