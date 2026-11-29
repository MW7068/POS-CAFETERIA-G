using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using Microsoft.Win32;
using System.Threading.Tasks;
using PosCafeteria.Dominio.Contratos;

namespace CafeDeMamaOliPOS
{
    public partial class MainWindow : Window
    {
        // =====================================================
        // VARIABLES PRINCIPALES
        // =====================================================

        private List<Product> _allProducts = new List<Product>();

        private string _currentCategory = string.Empty;
        private readonly ISesionLocalServicio _servicioAutenticacion;
        private readonly IGestionCatalogoServicio _servicioCatalogo;
        private SesionUsuarioDto? _sesion;
        private bool _operacionCatalogo;
        private bool _procesandoLogin;
        private bool EsAdministrador => _sesion?.Rol == "Administrador";

        private ObservableCollection<SaleSession> _saleSessions =
            new ObservableCollection<SaleSession>();

        private SaleSession _activeSession = new SaleSession();

        private int _sessionCounter = 1;
        private bool _isCapsLockOn = false;

        // =====================================================
        // SERIES Y CORRELATIVOS
        // =====================================================

        private string _serieBoleta = "B001";
        private int _correlativoBoleta = 1;

        private string _serieFactura = "F001";
        private int _correlativoFactura = 1;

        private const string _serieInterna = "VI01";
        private int _correlativoInterno = 1;

        private const string InternalType = "Venta Interna";

        private string _lastGeneratedSerieCorrelativo =
            "Comprobante";

        // =====================================================
        // REGISTROS DE GERENCIA
        // =====================================================

        private ObservableCollection<CompletedSaleRecord> _completedSales =
            new ObservableCollection<CompletedSaleRecord>();

        private ObservableCollection<CashMovementRecord> _currentShiftCashMovements =
            new ObservableCollection<CashMovementRecord>();

        private ObservableCollection<ShiftCloseRecord> _shiftCloseHistory =
            new ObservableCollection<ShiftCloseRecord>();

        private int _shiftCounter = 1;

        // =====================================================
        // FILTROS DE REPORTES
        // =====================================================

        private readonly Dictionary<DataGrid, Action> _filtrosReportes =
            new Dictionary<DataGrid, Action>();

        private readonly Dictionary<DataGrid, string> _periodosReportes =
            new Dictionary<DataGrid, string>();

        // =====================================================
        // ALMACENAMIENTO PERSISTENTE LOCAL
        // =====================================================

        private readonly bool _demoMode =
            Environment.GetEnvironmentVariable("MAMAOLI_DEMO") == "1";

        private FileStream? _stateLock;
        private bool _stateReady = false;

        private string StatePath => Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "CafeMamaOli",
            _demoMode ? "demo-202611" : "registro-local",
            "ventas.json");

        private static readonly JsonSerializerOptions StateOptions =
            new JsonSerializerOptions
            {
                WriteIndented = true,
                IgnoreReadOnlyProperties = true
            };

        // =====================================================
        // CONSTRUCTOR PRINCIPAL
        // =====================================================

        public MainWindow(ISesionLocalServicio autenticacion, IGestionCatalogoServicio catalogo)
        {
            _servicioAutenticacion = autenticacion ?? throw new ArgumentNullException(nameof(autenticacion));
            _servicioCatalogo = catalogo ?? throw new ArgumentNullException(nameof(catalogo));
            InitializeComponent();

            // Corte parcial explícito: no abrir ni escribir ventas.json.
            // Las operaciones comerciales quedan bloqueadas hasta integrar ventas/caja.
            _stateReady = false;
            InitializeFirstSession();
            FilterProducts();
            HighlightSelectedCategoryButton();

            CashMovementsListBox.ItemsSource =
                _currentShiftCashMovements;

            TxtLoginUser.Focus();
        }

        // =====================================================
        // COLORES DEL SISTEMA
        // =====================================================

        private static Brush CrearColor(string color)
        {
            return new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(color));
        }

        // =====================================================
        // PANTALLA DE INGRESO
        // =====================================================

        private void TxtLoginUser_GotFocus(
            object sender, RoutedEventArgs e)
        {
            BorderLoginError.Visibility = Visibility.Collapsed;
        }

        private void PwdLoginPassword_GotFocus(
            object sender, RoutedEventArgs e)
        {
            BorderLoginError.Visibility = Visibility.Collapsed;
            VirtualKeypadPanel.Visibility = Visibility.Visible;
        }

        private void PwdLoginPassword_MouseDown(
            object sender, MouseButtonEventArgs e)
        {
            BorderLoginError.Visibility = Visibility.Collapsed;
            VirtualKeypadPanel.Visibility = Visibility.Visible;
        }

        private void BtnHideKeypad_Click(
            object sender, RoutedEventArgs e)
        {
            VirtualKeypadPanel.Visibility = Visibility.Collapsed;
        }

        private void KeypadChar_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Content != null)
            {
                string ch = btn.Content.ToString() ?? string.Empty;

                PwdLoginPassword.Password +=
                    _isCapsLockOn ? ch.ToUpper() : ch.ToLower();

                BorderLoginError.Visibility = Visibility.Collapsed;
            }
        }

        private void KeypadCaps_Click(
            object sender, RoutedEventArgs e)
        {
            _isCapsLockOn = !_isCapsLockOn;

            BtnCapsLock.Background = _isCapsLockOn
                ? CrearColor("#FEE2E2")
                : Brushes.White;

            BtnCapsLock.Foreground = _isCapsLockOn
                ? CrearColor("#DC2626")
                : CrearColor("#1F2937");
        }

        private void KeypadBackspace_Click(
            object sender, RoutedEventArgs e)
        {
            if (PwdLoginPassword.Password.Length > 0)
            {
                PwdLoginPassword.Password =
                    PwdLoginPassword.Password.Substring(
                        0,
                        PwdLoginPassword.Password.Length - 1);
            }
        }

        private void KeypadClear_Click(
            object sender, RoutedEventArgs e)
        {
            PwdLoginPassword.Password = string.Empty;
        }

        private void LoginInput_KeyDown(
            object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                AttemptLogin();
        }

        private void BtnLoginSubmit_Click(
            object sender, RoutedEventArgs e)
        {
            AttemptLogin();
        }

        private async void AttemptLogin()
        {
            if (_procesandoLogin || _operacionCatalogo) return;
            _procesandoLogin = true;
            try
            {
                var resultado = await _servicioAutenticacion.IniciarSesionAsync(
                    new CredencialesIngreso(TxtLoginUser.Text.Trim(), PwdLoginPassword.Password));
                if (!resultado.Exitoso || resultado.Valor == null)
                {
                    TxtLoginError.Text = resultado.Error?.Mensaje ?? "No se pudo autenticar.";
                    BorderLoginError.Visibility = Visibility.Visible;
                    return;
                }
                _sesion = resultado.Valor;
                if (!await LoadCatalogAsync())
                {
                    _servicioAutenticacion.CerrarSesion(_sesion.SesionId);
                    _sesion = null;
                    return;
                }
                string nombre = _sesion.NombreUsuario;
                TxtLoggedUserName.Text = nombre;
                TxtLoggedUserInitials.Text = nombre.Substring(0, Math.Min(2, nombre.Length)).ToUpperInvariant();
                BorderLoginError.Visibility = Visibility.Collapsed;
                VirtualKeypadPanel.Visibility = Visibility.Collapsed;
                LoginScreenOverlay.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                if (_sesion != null) _servicioAutenticacion.CerrarSesion(_sesion.SesionId);
                _sesion = null;
                TxtLoginError.Text = "No se pudo iniciar sesión.";
                BorderLoginError.Visibility = Visibility.Visible;
                MessageBox.Show(ex.Message, "Inicio de sesión", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                PwdLoginPassword.Password = string.Empty;
                _procesandoLogin = false;
            }
        }

        private void BtnLogout_Click(
            object sender, RoutedEventArgs e)
        {
            if (_operacionCatalogo || _procesandoLogin) return;
            if (_sesion != null) _servicioAutenticacion.CerrarSesion(_sesion.SesionId);
            _sesion = null;
            _allProducts.Clear();
            _saleSessions.Clear();
            InitializeFirstSession();
            FilterProducts();
            ModalAddProductOverlay.Visibility = Visibility.Collapsed;
            TxtLoginUser.Text = string.Empty;
            PwdLoginPassword.Password = string.Empty;

            VirtualKeypadPanel.Visibility = Visibility.Collapsed;
            BorderLoginError.Visibility = Visibility.Collapsed;
            LoginScreenOverlay.Visibility = Visibility.Visible;

            TxtLoginUser.Focus();
        }

        // =====================================================
        // CATÁLOGO DE PRODUCTOS
        // =====================================================

        private async Task<bool> LoadCatalogAsync()
        {
            if (_sesion == null) return false;
            try
            {
                var productos = await _servicioCatalogo.ConsultarCatalogoAsync(
                    new FiltroCatalogoRequest(null, null, SoloActivos: !EsAdministrador));
                var categorias = await _servicioCatalogo.ListarCategoriasAsync();
                if (!productos.Exitoso || productos.Valor == null ||
                    !categorias.Exitoso || categorias.Valor == null)
                {
                    MessageBox.Show(productos.Error?.Mensaje ?? categorias.Error?.Mensaje ?? "No se pudo cargar el catálogo.");
                    _allProducts.Clear();
                    FilterProducts();
                    return false;
                }
                _allProducts = productos.Valor.Select(p => new Product
                {
                    Id = p.Id, Name = p.Nombre, Price = p.PrecioFinal,
                    Category = p.CategoriaNombre, Icon = p.Icono ?? IconoCategoria(p.CategoriaNombre),
                    IsActive = p.Activo
                }).ToList();
                ActualizarCategorias(categorias.Valor);
                HighlightSelectedCategoryButton();
                FilterProducts();
                return true;
            }
            catch (Exception ex)
            {
                _allProducts.Clear();
                FilterProducts();
                MessageBox.Show("Error al consultar el catálogo: " + ex.Message);
                return false;
            }
        }

        private static string IconoCategoria(string nombre) => nombre switch
        {
            "Cafés" => "☕", "Bebidas" => "🥤", "Parrillas" => "🍖",
            "Piqueos" => "🍟", "Postres" => "🍰", _ => "🍽"
        };

        private void ActualizarCategorias(IReadOnlyList<CategoriaCatalogoDto> categorias)
        {
            // Se conserva el estilo de tarjetas y se cargan los nombres reales.
            PanelCategoriasCatalogo.Children.Clear();
            var nombres = categorias.Select(c => c.Nombre).Concat(_allProducts.Select(p => p.Category))
                .Distinct(StringComparer.Ordinal).OrderBy(n => n).ToList();
            nombres.Insert(0, string.Empty);
            PanelCategoriasCatalogo.Columns = Math.Min(5, nombres.Count);
            foreach (string nombre in nombres)
            {
                var contenido = new StackPanel();
                contenido.Children.Add(new TextBlock { Text = nombre.Length == 0 ? "🍽" : IconoCategoria(nombre),
                    FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center });
                contenido.Children.Add(new TextBlock { Text = nombre.Length == 0 ? "Todos" : nombre,
                    FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 0) });
                var boton = new Button { Tag = nombre, Content = contenido,
                    Margin = new Thickness(4, 0, 4, 0), Style = (Style)FindResource("CategoryCardButtonStyle") };
                boton.Click += Category_Click;
                PanelCategoriasCatalogo.Children.Add(boton);
            }
            if (!nombres.Contains(_currentCategory)) _currentCategory = string.Empty;
            CmbNewProdCategory.Items.Clear();
            CmbNewProdCategory.Items.Add(new ComboBoxItem { Content = "Sin categoría" });
            foreach (var cat in categorias)
                CmbNewProdCategory.Items.Add(new ComboBoxItem { Content = cat.Nombre, Tag = cat.Id });
            CmbNewProdCategory.SelectedIndex = 0;
            CmbNewProdIcon.IsEnabled = false;
            CmbNewProdIcon.ToolTip = "El modelo actual no guarda iconos personalizados; se usa el icono de la categoría.";
        }

        private Customer CreateDefaultCustomer()
        {
            return new Customer
            {
                FullName = "Público General",
                Dni = "00000000",
                Phone = "-",
                Address = "Mostrador",
                Email = string.Empty
            };
        }

        // =====================================================
        // SESIONES Y MULTIVENTAS
        // =====================================================

        private void InitializeFirstSession()
        {
            var initialSession = new SaleSession
            {
                SessionId = _sessionCounter++,
                IgvPercent = 18m,
                IsTakeaway = false,
                ComprobanteType = "Boleta",
                Customer = CreateDefaultCustomer()
            };

            _saleSessions.Add(initialSession);

            SessionsListBox.ItemsSource = _saleSessions;
            TakeawaySessionsListBox.ItemsSource = _saleSessions;

            SwitchToSession(initialSession);
        }

        private void SwitchToSession(SaleSession? session)
        {
            if (session == null)
                return;

            _activeSession = session;

            CartListBox.ItemsSource = _activeSession.Items;

            TxtDiscount.Text =
                _activeSession.DiscountPercent.ToString(
                    "0.##",
                    CultureInfo.InvariantCulture);

            if (CmbIgvRate != null)
            {
                CmbIgvRate.SelectedIndex =
                    _activeSession.IgvPercent == 10.5m ? 1 : 0;
            }

            UpdateSessionHeaderUI();
            RecalculateTotals();
        }

        private void UpdateSessionHeaderUI()
        {
            if (TxtActiveSessionBadge == null ||
                TxtCheckoutCustomerName == null)
                return;

            var cust = _activeSession.Customer;

            TxtActiveSessionBadge.Text =
                $"{_activeSession.SessionTitle} • {cust.FullName}";

            if (_activeSession.IsTakeaway)
            {
                BadgeOrderType.Background = CrearColor("#B91C1C");
                TxtOrderTypeTag.Text = "🛵 PARA LLEVAR";
            }
            else
            {
                BadgeOrderType.Background = CrearColor("#DC2626");
                TxtOrderTypeTag.Text = "☕ EN LOCAL";
            }

            TxtCheckoutCustomerName.Text =
                $"👤 {cust.FullName}";

            TxtCheckoutCustomerDni.Text =
                $"DNI: {cust.Dni}";

            TxtCheckoutCustomerDetails.Text =
                $"📍 {cust.Address} • 📞 {cust.Phone}";

            if (!string.IsNullOrWhiteSpace(cust.Email))
            {
                TxtCheckoutCustomerEmail.Text =
                    $"✉️ {cust.Email}";

                TxtCheckoutCustomerEmail.Visibility =
                    Visibility.Visible;
            }
            else
            {
                TxtCheckoutCustomerEmail.Text = string.Empty;

                TxtCheckoutCustomerEmail.Visibility =
                    Visibility.Collapsed;
            }

            if (_activeSession.ComprobanteType == "Factura")
            {
                TxtCheckoutDocType.Text =
                    $"Comprobante: Factura ({_serieFactura}) " +
                    $"• RUC: {_activeSession.FacturaRuc}";
            }
            else if (_activeSession.ComprobanteType == InternalType)
            {
                TxtCheckoutDocType.Text =
                    $"Venta Interna (Serie: {_serieInterna})";
            }
            else
            {
                TxtCheckoutDocType.Text =
                    $"Comprobante: Boleta de Venta " +
                    $"(Serie: {_serieBoleta})";
            }

            var template = BtnCliente?.Template;

            if (template != null &&
                template.FindName("TxtSalesCount", BtnCliente)
                    is TextBlock countText)
            {
                countText.Text = _saleSessions.Count.ToString();
            }
        }

        // =====================================================
        // CATEGORÍAS Y BÚSQUEDA
        // =====================================================

        private void HighlightSelectedCategoryButton()
        {
            if (TxtCategoryBanner != null)
            {
                TxtCategoryBanner.Text =
                    $"✨ Carta: {(string.IsNullOrEmpty(_currentCategory) ? "Todos" : _currentCategory)}";
            }

            if (PanelCategoriasCatalogo == null) return;
            var categoryButtons = PanelCategoriasCatalogo.Children.OfType<Button>();

            foreach (var btn in categoryButtons)
            {
                if (btn == null)
                    continue;

                bool isSelected =
                    btn.Tag?.ToString() == _currentCategory;

                btn.Background = isSelected
                    ? CrearColor("#FEF2F2")
                    : Brushes.White;

                btn.BorderBrush = isSelected
                    ? CrearColor("#DC2626")
                    : CrearColor("#FCA5A5");

                btn.BorderThickness = isSelected
                    ? new Thickness(2.5)
                    : new Thickness(1.5);

                btn.Foreground = isSelected
                    ? CrearColor("#DC2626")
                    : CrearColor("#374151");
            }
        }

        private void FilterProducts()
        {
            if (ProductsItemsControl == null)
                return;

            string search =
                TxtSearch?.Text?.Trim().ToLower()
                ?? string.Empty;

            var filtered = _allProducts.Where(p =>
                (string.IsNullOrEmpty(search) &&
                 (string.IsNullOrEmpty(_currentCategory) || p.Category == _currentCategory)) ||
                (!string.IsNullOrEmpty(search) &&
                 p.Name.ToLower().Contains(search)))
                .ToList();

            ProductsItemsControl.ItemsSource = filtered;
        }

        private void Category_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag != null)
            {
                _currentCategory =
                    btn.Tag.ToString() ?? "Cafés";

                TxtSearch.Text = string.Empty;

                HighlightSelectedCategoryButton();
                FilterProducts();
            }
        }

        private void TxtSearch_TextChanged(
            object sender, TextChangedEventArgs e)
        {
            FilterProducts();
        }

        // =====================================================
        // TARJETAS DE PRODUCTOS
        // =====================================================

        private void ProductCard_MouseDown(
            object sender, MouseButtonEventArgs e)
        {
            if (sender is Border card)
            {
                card.RenderTransform =
                    new ScaleTransform(0.95, 0.95);
            }
        }

        private void ProductCard_Click(
            object sender, MouseButtonEventArgs e)
        {
            if (sender is Border card)
            {
                card.RenderTransform =
                    new ScaleTransform(1.05, 1.05);
            }

            if (sender is FrameworkElement element &&
                element.DataContext is Product product)
            {
                if (!product.IsActive)
                {
                    MessageBox.Show(
                        $"El producto '{product.Name}' está INACTIVO.",
                        "Producto Inactivo",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);

                    return;
                }

                var existing = _activeSession.Items
                    .FirstOrDefault(i => i.ProductId == product.Id);

                if (existing != null)
                {
                    existing.Quantity++;
                }
                else
                {
                    _activeSession.Items.Add(new CartItem
                    {
                        ProductId = product.Id,
                        Name = product.Name,
                        UnitPrice = product.Price,
                        Quantity = 1
                    });
                }

                RecalculateTotals();

                SessionsListBox.Items.Refresh();
                TakeawaySessionsListBox.Items.Refresh();
            }
        }

        // =====================================================
        // GESTIÓN DE PRODUCTOS
        // =====================================================

        private void BtnOpenAddProductModal_Click(
            object sender, RoutedEventArgs e)
        {
            if (!EsAdministrador || _operacionCatalogo)
            {
                MessageBox.Show("Se requiere una sesión de administrador para gestionar productos.");
                return;
            }
            TxtNewProdName.Text = string.Empty;
            TxtNewProdPrice.Text = string.Empty;

            CmbNewProdCategory.SelectedIndex = 0;
            CmbNewProdIcon.SelectedIndex = 0;

            RbProdActivo.IsChecked = true;

            ModalAddProductOverlay.Visibility =
                Visibility.Visible;

            TxtNewProdName.Focus();
        }

        private void BtnCloseAddProductModal_Click(
            object sender, RoutedEventArgs e)
        {
            ModalAddProductOverlay.Visibility =
                Visibility.Collapsed;
        }

        private async void BtnSaveNewProduct_Click(object sender, RoutedEventArgs e)
        {
            if (_operacionCatalogo || _sesion == null || !EsAdministrador) return;
            if (!decimal.TryParse(TxtNewProdPrice.Text.Replace(",", "."), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal precio))
            {
                MessageBox.Show("Ingrese un precio válido.");
                return;
            }
            int? categoriaId = (CmbNewProdCategory.SelectedItem as ComboBoxItem)?.Tag is int id ? id : null;
            _operacionCatalogo = true;
            try
            {
                var resultado = await _servicioCatalogo.GuardarProductoAsync(new GuardarProductoCatalogoRequest(
                    null, TxtNewProdName.Text.Trim(), precio, categoriaId, RbProdActivo.IsChecked == true,
                    _sesion.UsuarioId, _sesion.SesionId));
                if (!resultado.Exitoso)
                {
                    MessageBox.Show(resultado.Error?.Mensaje ?? "No se pudo registrar el producto.");
                    return;
                }
                ModalAddProductOverlay.Visibility = Visibility.Collapsed;
                _currentCategory = string.Empty;
                if (!await LoadCatalogAsync())
                    MessageBox.Show("El producto se guardó. Vuelva a iniciar sesión para actualizar el catálogo.");
            }
            catch (Exception ex) { MessageBox.Show("No se pudo completar la operación: " + ex.Message); }
            finally { _operacionCatalogo = false; }
        }

        private async void BtnToggleProductStatus_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Button btn && btn.Tag is Product producto)
                await CambiarEstadoCatalogoAsync(producto, !producto.IsActive);
        }

        private async void BtnDeleteCatalogProduct_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EsAdministrador || _operacionCatalogo) return;
            if (sender is Button btn && btn.Tag is Product producto && producto.IsActive &&
                MessageBox.Show($"¿Desactivar '{producto.Name}'? Se conservará su historial.",
                    "Desactivar producto", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                await CambiarEstadoCatalogoAsync(producto, false);
        }

        private async Task CambiarEstadoCatalogoAsync(Product producto, bool activo)
        {
            if (_operacionCatalogo || _sesion == null || !EsAdministrador)
            {
                MessageBox.Show("Se requiere una sesión de administrador para gestionar productos.");
                return;
            }
            _operacionCatalogo = true;
            try
            {
                var resultado = await _servicioCatalogo.CambiarEstadoProductoAsync(
                    new EstadoProductoCatalogoRequest(producto.Id, activo, _sesion.UsuarioId, _sesion.SesionId));
                if (!resultado.Exitoso)
                {
                    MessageBox.Show(resultado.Error?.Mensaje ?? "No se pudo modificar el estado.");
                    return;
                }
                if (!await LoadCatalogAsync())
                    MessageBox.Show("El estado se guardó. Vuelva a iniciar sesión para actualizar el catálogo.");
            }
            catch (Exception ex) { MessageBox.Show("No se pudo completar la operación: " + ex.Message); }
            finally { _operacionCatalogo = false; }
        }

        // =====================================================
        // CONTROLES DEL CARRITO
        // =====================================================

        private void IncreaseQty_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is Button btn &&
                btn.Tag is CartItem item)
            {
                item.Quantity++;

                RecalculateTotals();
                SessionsListBox.Items.Refresh();
            }
        }

        private void DecreaseQty_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is Button btn &&
                btn.Tag is CartItem item)
            {
                if (item.Quantity > 1)
                    item.Quantity--;
                else
                    _activeSession.Items.Remove(item);

                RecalculateTotals();
                SessionsListBox.Items.Refresh();
            }
        }

        private void RemoveItem_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is Button btn &&
                btn.Tag is CartItem item)
            {
                _activeSession.Items.Remove(item);

                RecalculateTotals();
                SessionsListBox.Items.Refresh();
            }
        }

        private void TxtDiscount_TextChanged(
            object sender, TextChangedEventArgs e)
        {
            if (_activeSession == null)
                return;

            if (decimal.TryParse(
                TxtDiscount.Text,
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out decimal disc) &&
                disc >= 0 && disc <= 100)
            {
                _activeSession.DiscountPercent = disc;
            }
            else
            {
                _activeSession.DiscountPercent = 0;
            }

            RecalculateTotals();
        }

        private void CmbIgvRate_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (_activeSession == null ||
                CmbIgvRate?.SelectedItem
                    is not ComboBoxItem selectedItem)
                return;

            if (decimal.TryParse(
                selectedItem.Tag?.ToString(),
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out decimal igvRate))
            {
                _activeSession.IgvPercent = igvRate;

                RecalculateTotals();
                SessionsListBox?.Items.Refresh();
            }
        }

        // =====================================================
        // CORRECCIÓN: PRECIOS FINALES, DESCUENTOS E IGV INCLUIDO
        // =====================================================

        private static decimal Moneda(decimal importe)
        {
            return Math.Round(
                importe,
                2,
                MidpointRounding.AwayFromZero);
        }

        private void RecalculateTotals()
        {
            if (_activeSession == null ||
                TxtSubTotal == null ||
                TxtTax == null ||
                TxtTotal == null ||
                BtnPay == null)
            {
                return;
            }

            var venta = _activeSession;

            // Los precios del catálogo ya incluyen IGV.

            venta.GrossAmount = Moneda(
                venta.Items.Sum(i => i.LineTotal));

            // Calcular el importe del descuento.

            venta.DiscountAmount = Moneda(
                venta.GrossAmount *
                venta.DiscountPercent / 100m);

            // Total final sin volver a sumar el impuesto.

            venta.CachedTotal =
                venta.GrossAmount -
                venta.DiscountAmount;

            // Desglosar la base imponible.

            venta.TaxableBase = Moneda(
                venta.CachedTotal /
                (1m + venta.IgvPercent / 100m));

            // Obtener el IGV incluido.

            venta.TaxAmount =
                venta.CachedTotal -
                venta.TaxableBase;

            // Actualizar la interfaz.

            TxtSubTotal.Text =
                $"S/ {venta.TaxableBase:F2}";

            TxtTax.Text =
                $"S/ {venta.TaxAmount:F2}";

            TxtTotal.Text =
                $"S/ {venta.CachedTotal:F2}";

            BtnPay.Content =
                $"Cobrar (S/ {venta.CachedTotal:F2})";
        }

        // =====================================================
        // GESTIÓN DE CLIENTES
        // =====================================================

        private void BtnCliente_Click(
            object sender, RoutedEventArgs e)
        {
            OpenClienteModal();
        }

        private void CheckoutCustomerCard_Click(
            object sender, MouseButtonEventArgs e)
        {
            OpenClienteModal();
        }

        private void OpenClienteModal()
        {
            ResetValidationUI();

            TxtClienteNombre.Text =
                _activeSession.Customer.FullName == "Público General"
                ? string.Empty
                : _activeSession.Customer.FullName;

            TxtClienteDni.Text =
                _activeSession.Customer.Dni == "00000000"
                ? string.Empty
                : _activeSession.Customer.Dni;

            TxtClienteTelefono.Text =
                _activeSession.Customer.Phone == "-"
                ? string.Empty
                : _activeSession.Customer.Phone;

            TxtClienteDireccion.Text =
                _activeSession.Customer.Address == "Mostrador"
                ? string.Empty
                : _activeSession.Customer.Address;

            TxtClienteCorreo.Text =
                _activeSession.Customer.Email;

            SessionsListBox.Items.Refresh();

            ModalClienteOverlay.Visibility =
                Visibility.Visible;
        }

        private void BtnCloseModal_Click(
            object sender, RoutedEventArgs e)
        {
            ResetValidationUI();

            ModalClienteOverlay.Visibility =
                Visibility.Collapsed;
        }

        private void NumericOnly_PreviewTextInput(
            object sender, TextCompositionEventArgs e)
        {
            e.Handled =
                !Regex.IsMatch(e.Text, "^[0-9]+$");
        }

        private void DecimalOnly_PreviewTextInput(
            object sender, TextCompositionEventArgs e)
        {
            e.Handled =
                !Regex.IsMatch(e.Text, @"^[0-9\.]+$");
        }

        private void NumericOnly_Pasting(
            object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                string text =
                    (string)e.DataObject.GetData(typeof(string));

                if (!Regex.IsMatch(text, "^[0-9]+$"))
                    e.CancelCommand();
            }
            else
            {
                e.CancelCommand();
            }
        }

        private void InputCliente_TextChanged(
            object sender, TextChangedEventArgs e)
        {
            if (sender is TextBox tb)
            {
                tb.ClearValue(Border.BorderBrushProperty);
            }

            if (BorderValidationError != null &&
                BorderValidationError.Visibility ==
                    Visibility.Visible)
            {
                BorderValidationError.Visibility =
                    Visibility.Collapsed;
            }
        }

        private void ResetValidationUI()
        {
            BorderValidationError.Visibility =
                Visibility.Collapsed;

            TxtValidationError.Text = string.Empty;

            TxtClienteNombre.ClearValue(
                Border.BorderBrushProperty);

            TxtClienteDni.ClearValue(
                Border.BorderBrushProperty);

            TxtClienteTelefono.ClearValue(
                Border.BorderBrushProperty);

            TxtClienteDireccion.ClearValue(
                Border.BorderBrushProperty);

            TxtClienteCorreo.ClearValue(
                Border.BorderBrushProperty);
        }

        private void ShowValidationError(
            string message,
            TextBox invalidControl)
        {
            TxtValidationError.Text =
                $"⚠️ {message}";

            BorderValidationError.Visibility =
                Visibility.Visible;

            invalidControl.BorderBrush = Brushes.Red;
            invalidControl.Focus();

            MessageBox.Show(
                message,
                "Error en Registro de Cliente",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        private bool ValidateCustomerFields(
            out Customer customer)
        {
            customer = new Customer();

            ResetValidationUI();

            string nombre = TxtClienteNombre.Text.Trim();
            string dni = TxtClienteDni.Text.Trim();
            string telefono = TxtClienteTelefono.Text.Trim();
            string direccion = TxtClienteDireccion.Text.Trim();
            string correo = TxtClienteCorreo.Text.Trim();

            if (string.IsNullOrWhiteSpace(nombre) ||
                nombre.Length < 3)
            {
                ShowValidationError(
                    "Ingrese el nombre y apellido completo del cliente.",
                    TxtClienteNombre);

                return false;
            }

            if (!Regex.IsMatch(dni, @"^\d{8}$"))
            {
                ShowValidationError(
                    "El DNI debe contener exactamente 8 dígitos.",
                    TxtClienteDni);

                return false;
            }

            if (!Regex.IsMatch(telefono, @"^\d{6,15}$"))
            {
                ShowValidationError(
                    "Ingrese un número telefónico válido.",
                    TxtClienteTelefono);

                return false;
            }

            if (string.IsNullOrWhiteSpace(direccion) ||
                direccion.Length < 4)
            {
                ShowValidationError(
                    "Ingrese una dirección válida.",
                    TxtClienteDireccion);

                return false;
            }

            if (!string.IsNullOrEmpty(correo) &&
                !Regex.IsMatch(
                    correo,
                    @"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$"))
            {
                ShowValidationError(
                    "Ingrese un correo electrónico válido.",
                    TxtClienteCorreo);

                return false;
            }

            customer = new Customer
            {
                FullName = nombre,
                Dni = dni,
                Phone = telefono,
                Address = direccion,
                Email = correo
            };

            return true;
        }

        private void BtnGuardarClienteActual_Click(
            object sender, RoutedEventArgs e)
        {
            if (ValidateCustomerFields(
                out Customer updatedCustomer))
            {
                _activeSession.Customer = updatedCustomer;

                UpdateSessionHeaderUI();
                SessionsListBox.Items.Refresh();

                ModalClienteOverlay.Visibility =
                    Visibility.Collapsed;
            }
        }

        private void BtnNuevaMultiventa_Click(
            object sender, RoutedEventArgs e)
        {
            if (ValidateCustomerFields(
                out Customer newCustomer))
            {
                var newSession = new SaleSession
                {
                    SessionId = _sessionCounter++,
                    IgvPercent = _activeSession.IgvPercent,
                    IsTakeaway = false,
                    Customer = newCustomer
                };

                _saleSessions.Add(newSession);

                SwitchToSession(newSession);
                SessionsListBox.Items.Refresh();

                ModalClienteOverlay.Visibility =
                    Visibility.Collapsed;
            }
        }

        private void SessionsListBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (SessionsListBox.SelectedItem
                is SaleSession selected)
            {
                SwitchToSession(selected);

                ModalClienteOverlay.Visibility =
                    Visibility.Collapsed;

                SessionsListBox.SelectedItem = null;
            }
        }

        // =====================================================
        // PEDIDOS PARA LLEVAR
        // =====================================================

        private void BtnOpenTakeawayModal_Click(
            object sender, RoutedEventArgs e)
        {
            RbTakeawayBoleta.IsChecked =
                _activeSession.ComprobanteType != "Factura";

            RbTakeawayFactura.IsChecked =
                _activeSession.ComprobanteType == "Factura";

            TxtTakeawayNombre.Text =
                _activeSession.Customer.FullName == "Público General"
                ? string.Empty
                : _activeSession.Customer.FullName;

            TxtTakeawayDni.Text =
                _activeSession.Customer.Dni == "00000000"
                ? string.Empty
                : _activeSession.Customer.Dni;

            TxtTakeawayTelefono.Text =
                _activeSession.Customer.Phone == "-"
                ? string.Empty
                : _activeSession.Customer.Phone;

            TxtTakeawayDireccion.Text =
                _activeSession.Customer.Address == "Mostrador"
                ? string.Empty
                : _activeSession.Customer.Address;

            TxtTakeawayCorreo.Text =
                _activeSession.Customer.Email;

            TxtTakeawayRuc.Text =
                _activeSession.FacturaRuc;

            TxtTakeawayRazonSocial.Text =
                _activeSession.FacturaRazonSocial;

            TxtTakeawayDirFiscal.Text =
                _activeSession.FacturaDireccion;

            TakeawaySessionsListBox.Items.Refresh();

            ModalTakeawayOverlay.Visibility =
                Visibility.Visible;
        }

        private void BtnCloseTakeawayModal_Click(
            object sender, RoutedEventArgs e)
        {
            ModalTakeawayOverlay.Visibility =
                Visibility.Collapsed;
        }

        private void TakeawayDocType_Changed(
            object sender, RoutedEventArgs e)
        {
            if (PanelTakeawayFactura == null)
                return;

            PanelTakeawayFactura.Visibility =
                RbTakeawayFactura.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private bool ValidateTakeawayForm(
            out Customer customer,
            out string docType,
            out string ruc,
            out string razonSocial,
            out string dirFiscal)
        {
            customer = new Customer();

            docType = RbTakeawayFactura.IsChecked == true
                ? "Factura"
                : "Boleta";

            ruc = TxtTakeawayRuc.Text.Trim();
            razonSocial = TxtTakeawayRazonSocial.Text.Trim();
            dirFiscal = TxtTakeawayDirFiscal.Text.Trim();

            string nombre = TxtTakeawayNombre.Text.Trim();
            string dni = TxtTakeawayDni.Text.Trim();
            string telefono = TxtTakeawayTelefono.Text.Trim();
            string direccion = TxtTakeawayDireccion.Text.Trim();
            string correo = TxtTakeawayCorreo.Text.Trim();

            if (string.IsNullOrWhiteSpace(nombre) ||
                nombre.Length < 3)
            {
                MessageBox.Show(
                    "Ingrese el nombre completo del cliente.");

                TxtTakeawayNombre.Focus();
                return false;
            }

            if (!Regex.IsMatch(dni, @"^\d{8}$"))
            {
                MessageBox.Show(
                    "Ingrese un DNI válido de 8 dígitos.");

                TxtTakeawayDni.Focus();
                return false;
            }

            if (!Regex.IsMatch(telefono, @"^\d{6,15}$"))
            {
                MessageBox.Show(
                    "Ingrese un teléfono válido.");

                TxtTakeawayTelefono.Focus();
                return false;
            }

            if (string.IsNullOrWhiteSpace(direccion))
            {
                MessageBox.Show(
                    "Ingrese la dirección de entrega.");

                TxtTakeawayDireccion.Focus();
                return false;
            }

            if (!string.IsNullOrEmpty(correo) &&
                !Regex.IsMatch(
                    correo,
                    @"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$"))
            {
                MessageBox.Show(
                    "Ingrese un correo electrónico válido.");

                TxtTakeawayCorreo.Focus();
                return false;
            }

            if (docType == "Factura")
            {
                if (!Regex.IsMatch(ruc, @"^\d{11}$"))
                {
                    MessageBox.Show(
                        "El RUC debe tener 11 dígitos.");

                    TxtTakeawayRuc.Focus();
                    return false;
                }

                if (string.IsNullOrWhiteSpace(razonSocial) ||
                    string.IsNullOrWhiteSpace(dirFiscal))
                {
                    MessageBox.Show(
                        "Complete la Razón Social y Dirección Fiscal.");

                    return false;
                }
            }

            customer = new Customer
            {
                FullName = nombre,
                Dni = dni,
                Phone = telefono,
                Address = direccion,
                Email = correo
            };

            return true;
        }

        private void BtnConvertCurrentToTakeaway_Click(
            object sender, RoutedEventArgs e)
        {
            if (ValidateTakeawayForm(
                out Customer cust,
                out string docType,
                out string ruc,
                out string razon,
                out string dirFiscal))
            {
                _activeSession.IsTakeaway = true;
                _activeSession.Customer = cust;
                _activeSession.ComprobanteType = docType;
                _activeSession.FacturaRuc = ruc;
                _activeSession.FacturaRazonSocial = razon;
                _activeSession.FacturaDireccion = dirFiscal;

                UpdateSessionHeaderUI();

                TakeawaySessionsListBox.Items.Refresh();
                SessionsListBox.Items.Refresh();

                ModalTakeawayOverlay.Visibility =
                    Visibility.Collapsed;
            }
        }

        private void BtnCreateNewTakeawaySession_Click(
            object sender, RoutedEventArgs e)
        {
            if (ValidateTakeawayForm(
                out Customer cust,
                out string docType,
                out string ruc,
                out string razon,
                out string dirFiscal))
            {
                var takeawaySession = new SaleSession
                {
                    SessionId = _sessionCounter++,
                    IsTakeaway = true,
                    IgvPercent = _activeSession.IgvPercent,
                    Customer = cust,
                    ComprobanteType = docType,
                    FacturaRuc = ruc,
                    FacturaRazonSocial = razon,
                    FacturaDireccion = dirFiscal
                };

                _saleSessions.Add(takeawaySession);

                SwitchToSession(takeawaySession);

                TakeawaySessionsListBox.Items.Refresh();
                SessionsListBox.Items.Refresh();

                ModalTakeawayOverlay.Visibility =
                    Visibility.Collapsed;
            }
        }

        private void TakeawaySessionsListBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (TakeawaySessionsListBox.SelectedItem
                is SaleSession selected)
            {
                SwitchToSession(selected);

                ModalTakeawayOverlay.Visibility =
                    Visibility.Collapsed;

                TakeawaySessionsListBox.SelectedItem = null;
            }
        }

        // =====================================================
        // VENTANA COBRAR
        // =====================================================

        private void UpdateCheckoutSeriePreview()
        {
            if (TxtCheckoutSeriePreview == null)
                return;

            if (RbVentaInterna?.IsChecked == true)
            {
                TxtCheckoutSeriePreview.Text =
                    $"Numeración Interna: " +
                    $"{_serieInterna}-{_correlativoInterno:D6}";
            }
            else if (RbFactura?.IsChecked == true)
            {
                TxtCheckoutSeriePreview.Text =
                    $"Serie Asignada: " +
                    $"{_serieFactura}-{_correlativoFactura:D6}";
            }
            else
            {
                TxtCheckoutSeriePreview.Text =
                    $"Serie Asignada: " +
                    $"{_serieBoleta}-{_correlativoBoleta:D6}";
            }
        }

        private void BtnOpenCheckoutModal_Click(
            object sender, RoutedEventArgs e)
        {
            if (!_stateReady)
            {
                MessageBox.Show(
                    "El recorrido de ventas SQLite está pendiente de integración. No se registran ventas en este avance.");

                return;
            }

            if (_activeSession.Items.Count == 0)
            {
                MessageBox.Show(
                    "Agregue al menos un producto antes de cobrar.",
                    "Detalle Vacío",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            // Actualizar los importes antes de abrir el cobro.

            RecalculateTotals();

            RbVentaInterna.IsChecked = false;

            RbBoleta.IsChecked =
                _activeSession.ComprobanteType != "Factura";

            RbFactura.IsChecked =
                _activeSession.ComprobanteType == "Factura";

            TxtBoletaNombre.Text =
                _activeSession.Customer.FullName;

            TxtBoletaDni.Text =
                _activeSession.Customer.Dni;

            TxtFacturaRuc.Text =
                _activeSession.FacturaRuc;

            TxtFacturaRazonSocial.Text =
                _activeSession.FacturaRazonSocial;

            TxtFacturaDireccion.Text =
                !string.IsNullOrWhiteSpace(
                    _activeSession.FacturaDireccion)
                ? _activeSession.FacturaDireccion
                : (_activeSession.Customer.Address == "Mostrador"
                    ? string.Empty
                    : _activeSession.Customer.Address);

            TxtModalTotalCobrar.Text =
                $"S/ {_activeSession.CachedTotal:F2}";

            CmbPaymentMethod.SelectedIndex = 0;

            TxtMontoRecibido.Text =
                _activeSession.CachedTotal.ToString(
                    "F2",
                    CultureInfo.InvariantCulture);

            ComprobanteType_Changed(this, e);
            RecalculateVueltoOrTip();

            ModalCheckoutOverlay.Visibility =
                Visibility.Visible;
        }

        private void BtnCloseCheckoutModal_Click(
            object sender, RoutedEventArgs e)
        {
            ModalCheckoutOverlay.Visibility =
                Visibility.Collapsed;
        }

        private void ComprobanteType_Changed(
            object sender, RoutedEventArgs e)
        {
            if (PanelBoletaFields == null ||
                PanelFacturaFields == null ||
                PanelVentaInterna == null ||
                RbVentaInterna == null ||
                RbBoleta == null ||
                RbFactura == null ||
                BtnConfirmarPago == null)
                return;

            PanelBoletaFields.Visibility =
                RbBoleta.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

            PanelFacturaFields.Visibility =
                RbFactura.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

            PanelVentaInterna.Visibility =
                RbVentaInterna.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

            BtnConfirmarPago.Content =
                RbVentaInterna.IsChecked == true
                ? "Registrar Venta Interna"
                : "Confirmar y registrar comprobante";

            UpdateCheckoutSeriePreview();
        }

        // =====================================================
        // MÉTODOS DE PAGO Y PROPINAS
        // =====================================================

        private void CmbPaymentMethod_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            RecalculateVueltoOrTip();
        }

        private void TxtMontoRecibido_TextChanged(
            object sender, TextChangedEventArgs e)
        {
            RecalculateVueltoOrTip();
        }
        // =========================================================
        // VALIDACIÓN DE IMPORTES MONETARIOS
        // =========================================================

        private bool TryLeerMontoRecibido(out decimal monto)
        {
        monto = 0m;

         if (TxtMontoRecibido == null)
        return false;

        string texto = TxtMontoRecibido.Text
        .Trim()
        .Replace(",", ".");

        if (!Regex.IsMatch(texto, @"^[0-9]+(\.[0-9]{1,2})?$"))
        {
        return false;
        }

        return decimal.TryParse(
        texto,
        NumberStyles.AllowDecimalPoint,
        CultureInfo.InvariantCulture,
        out monto
            ) && monto >= 0m;
        }
        private void RecalculateVueltoOrTip()
{
    if (TxtVuelto == null ||
        _activeSession == null ||
        LblVueltoOPropina == null ||
        BannerCardTipInfo == null ||
        TxtMontoRecibido == null ||
        LblMontoRecibido == null ||
        CmbPaymentMethod == null)
    {
        return;
    }

    string metodo =
        (CmbPaymentMethod.SelectedItem as ComboBoxItem)
        ?.Content?.ToString() ?? string.Empty;

    bool esEfectivo =
        metodo == "Efectivo";

    bool esDigital =
        metodo == "Tarjeta" ||
        metodo == "Yape / Plin" ||
        metodo == "Yape" ||
        metodo == "Plin";

    decimal total =
        _activeSession.CachedTotal;

    BannerCardTipInfo.Visibility =
        Visibility.Collapsed;

    LblMontoRecibido.Text = esEfectivo
        ? "Monto Recibido (S/)"
        : "Monto Cobrado (S/)";

    LblVueltoOPropina.Text = esEfectivo
        ? "Vuelto (S/)"
        : "Validación de pago";

    if (!esEfectivo && !esDigital)
    {
        TxtVuelto.Text = "Seleccione método de pago";
        TxtVuelto.Foreground = Brushes.Red;

        return;
    }

    if (!TryLeerMontoRecibido(out decimal recibido))
    {
        TxtVuelto.Text = "Monto inválido";
        TxtVuelto.Foreground = Brushes.Red;

        return;
    }

    decimal diferencia = recibido - total;

    // =====================================================
    // PAGO EN EFECTIVO
    // =====================================================

    if (esEfectivo)
    {
        if (diferencia < 0m)
        {
            TxtVuelto.Text = "Falta monto";
            TxtVuelto.Foreground = Brushes.Red;

            return;
        }

        TxtVuelto.Text = $"S/ {diferencia:F2}";

        TxtVuelto.Foreground =
            CrearColor("#059669");

        return;
    }

    // =====================================================
    // PAGO DIGITAL
    // =====================================================

    if (recibido != total)
             {
            TxtVuelto.Text = "Importe incorrecto";

             TxtVuelto.Foreground =
            Brushes.Red;

                 return;
            }

            TxtVuelto.Text = "Importe correcto";

            TxtVuelto.Foreground =
        CrearColor("#059669");
        }

        // =====================================================
        // CONSULTA SIMULADA RENIEC
        // =====================================================

        private void BtnConsultarReniec_Click(
            object sender, RoutedEventArgs e)
        {
            string dni = TxtBoletaDni.Text.Trim();

            if (!Regex.IsMatch(dni, @"^\d{8}$"))
            {
                MessageBox.Show(
                    "Ingrese un DNI válido de 8 dígitos.",
                    "Consulta RENIEC",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                TxtBoletaDni.Focus();
                return;
            }

            if (!_demoMode)
            {
                MessageBox.Show(
                    "La consulta RENIEC real no está integrada. " +
                    "Ingrese los datos verificados manualmente.");

                return;
            }

            var padronReniec = new Dictionary<string, string>
            {
                { "12345678", "María Elena Quispe Huamán" },
                { "87654321", "Carlos Alberto Mendoza Rojas" },
                { "45678912", "Lucía Fernanda Torres Condori" },
                { "71234568", "Jorge Luis Paredes Mamani" },
                { "00000000", "Público General" }
            };

            if (padronReniec.TryGetValue(
                dni, out string? nombreEncontrado))
            {
                TxtBoletaNombre.Text =
                    nombreEncontrado;
            }
            else
            {
                string[] nombres =
                {
                    "Ana Sofía",
                    "Luis Miguel",
                    "Valeria Rosa",
                    "Diego Armando",
                    "Carmen Rosa"
                };

                string[] apellidos =
                {
                    "Vargas Quispe",
                    "Salazar Flores",
                    "Gutiérrez Chávez",
                    "Ramos Huanca",
                    "Castillo Pérez"
                };

                int idx =
                    int.Parse(dni.Substring(6, 2))
                    % nombres.Length;

                TxtBoletaNombre.Text =
                    $"{nombres[idx]} {apellidos[idx]}";
            }

            MessageBox.Show(
                $"CONSULTA SIMULADA\n\n" +
                $"DNI: {dni}\n" +
                $"Titular: {TxtBoletaNombre.Text}",
                "RENIEC - Demostración",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        // =====================================================
        // CONSULTA SIMULADA SUNAT
        // =====================================================

        private void BtnConsultarSunat_Click(
            object sender, RoutedEventArgs e)
        {
            string ruc = TxtFacturaRuc.Text.Trim();

            if (!Regex.IsMatch(ruc, @"^\d{11}$"))
            {
                MessageBox.Show(
                    "Ingrese un RUC válido de 11 dígitos.",
                    "Consulta SUNAT",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                TxtFacturaRuc.Focus();
                return;
            }

            if (!_demoMode)
            {
                MessageBox.Show(
                    "La consulta SUNAT real no está integrada. " +
                    "Ingrese los datos verificados manualmente.");

                return;
            }

            var padronSunat =
                new Dictionary<string, (string Razon, string Direccion)>
                {
                    {
                        "20512345678",
                        (
                            "INVERSIONES GASTRONOMICAS DEMO S.A.C.",
                            "DIRECCIÓN FICTICIA - CUSCO"
                        )
                    },
                    {
                        "20601234567",
                        (
                            "CORPORACION HOTELERA DEMO E.I.R.L.",
                            "DIRECCIÓN FICTICIA - CUSCO"
                        )
                    },
                    {
                        "10456789123",
                        (
                            "CLIENTE DE PRUEBA",
                            "DIRECCIÓN FICTICIA - CUSCO"
                        )
                    }
                };

            if (padronSunat.TryGetValue(ruc, out var infoSunat))
            {
                TxtFacturaRazonSocial.Text =
                    infoSunat.Razon;

                TxtFacturaDireccion.Text =
                    infoSunat.Direccion;
            }
            else if (ruc.StartsWith("20"))
            {
                TxtFacturaRazonSocial.Text =
                    $"EMPRESA COMERCIAL DEMO " +
                    $"{ruc.Substring(7, 4)} S.A.C.";

                TxtFacturaDireccion.Text =
                    "DIRECCIÓN FICTICIA - CUSCO";
            }
            else
            {
                TxtFacturaRazonSocial.Text =
                    $"CLIENTE DEMO {ruc.Substring(7, 4)}";

                TxtFacturaDireccion.Text =
                    "DIRECCIÓN FICTICIA - CUSCO";
            }

            MessageBox.Show(
                $"CONSULTA SIMULADA\n\n" +
                $"RUC: {ruc}\n" +
                $"Razón Social: {TxtFacturaRazonSocial.Text}",
                "SUNAT - Demostración",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        // =====================================================
        // CONFIRMAR Y REGISTRAR VENTA
        // =====================================================

        private void BtnConfirmarPagoFinal_Click(
            object sender, RoutedEventArgs e)
        {
            if (!_stateReady ||
                _activeSession.Items.Count == 0)
            {
                MessageBox.Show(
                    "No hay una venta disponible para registrar.");

                return;
            }

            // Recalcular antes de conservar los importes históricos.

            RecalculateTotals();

            string metodoPago =
                (CmbPaymentMethod.SelectedItem as ComboBoxItem)
                ?.Content?.ToString() ?? "Efectivo";

            string docType;
            string serieCorrelativo;
            string docNumber;
            string clientName;
            string clientAddress;

            // ================= VENTA INTERNA =================

            if (RbVentaInterna.IsChecked == true)
            {
                docType = InternalType;

                serieCorrelativo =
                    $"{_serieInterna}-{_correlativoInterno:D6}";

                docNumber = _activeSession.Customer.Dni;
                clientName = _activeSession.Customer.FullName;
                clientAddress = _activeSession.Customer.Address;
            }

            // ================= BOLETA =================

            else if (RbBoleta.IsChecked == true)
            {
                string nombreBoleta =
                    TxtBoletaNombre.Text.Trim();

                string dniBoleta =
                    TxtBoletaDni.Text.Trim();

                if (string.IsNullOrWhiteSpace(nombreBoleta) ||
                    !Regex.IsMatch(dniBoleta, @"^\d{8}$"))
                {
                    MessageBox.Show(
                        "Ingrese el nombre y un DNI válido de 8 dígitos.",
                        "Validación Boleta",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                docType = "Boleta";

                serieCorrelativo =
                    $"{_serieBoleta}-{_correlativoBoleta:D6}";

                docNumber = dniBoleta;
                clientName = nombreBoleta;
                clientAddress = _activeSession.Customer.Address;
            }

            // ================= FACTURA =================

            else if (RbFactura.IsChecked == true)
            {
                string ruc =
                    TxtFacturaRuc.Text.Trim();

                string razonSocial =
                    TxtFacturaRazonSocial.Text.Trim();

                string dirFiscal =
                    TxtFacturaDireccion.Text.Trim();

                if (!Regex.IsMatch(ruc, @"^\d{11}$"))
                {
                    MessageBox.Show(
                        "El RUC debe contener exactamente 11 dígitos.",
                        "Validación Factura",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    TxtFacturaRuc.Focus();
                    return;
                }

                if (string.IsNullOrWhiteSpace(razonSocial) ||
                    string.IsNullOrWhiteSpace(dirFiscal))
                {
                    MessageBox.Show(
                        "Complete la Razón Social y Dirección Fiscal.",
                        "Validación Factura",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                docType = "Factura";

                serieCorrelativo =
                    $"{_serieFactura}-{_correlativoFactura:D6}";

                docNumber = ruc;
                clientName = razonSocial;
                clientAddress = dirFiscal;
            }
            else
            {
                MessageBox.Show(
                    "Seleccione el tipo de registro.");

                return;
            }

            // ================= VALIDAR MONTO =================

if (!TryLeerMontoRecibido(out decimal recibido))
{
    MessageBox.Show(
        "Ingrese un monto recibido válido.",
        "Monto Inválido",
        MessageBoxButton.OK,
        MessageBoxImage.Warning);

    return;
}

decimal totalVenta =
    _activeSession.CachedTotal;

bool esEfectivo =
    metodoPago == "Efectivo";

bool esDigital =
    metodoPago == "Tarjeta" ||
    metodoPago == "Yape / Plin" ||
    metodoPago == "Yape" ||
    metodoPago == "Plin";

if (!esEfectivo && !esDigital)
{
    MessageBox.Show(
        "Seleccione un método de pago válido.",
        "Método de Pago",
        MessageBoxButton.OK,
        MessageBoxImage.Warning);

    return;
}

// =========================================================
// VALIDACIÓN DE EFECTIVO
// =========================================================

if (esEfectivo && recibido < totalVenta)
{
    MessageBox.Show(
        "El monto recibido es menor al total a pagar.",
        "Monto Insuficiente",
        MessageBoxButton.OK,
        MessageBoxImage.Warning);

    return;
}

// =========================================================
// VALIDACIÓN DE PAGOS DIGITALES
// =========================================================

if (esDigital && recibido != totalVenta)
{
    MessageBox.Show(
        "El importe del pago digital debe ser exacto.\n\n" +
        $"Total de la venta: S/ {totalVenta:F2}\n" +
        $"Monto recibido: S/ {recibido:F2}\n\n" +
        "Los pagos digitales no generan vuelto " +
        "ni propinas automáticas.",
        "Importe Digital Incorrecto",
        MessageBoxButton.OK,
        MessageBoxImage.Warning);

    return;
}

// =========================================================
// CONFIRMACIÓN MANUAL DE PAGO DIGITAL
// =========================================================

            if (esDigital)
        {
        var confirmacion = MessageBox.Show(
        "¿Confirma haber verificado la recepción del pago?\n\n" +
        $"Método: {metodoPago}\n" +
        $"Importe: S/ {totalVenta:F2}",
        "Confirmar Pago Digital",
        MessageBoxButton.YesNo,
        MessageBoxImage.Question);

            if (confirmacion != MessageBoxResult.Yes)
                {
             return;
                }
            }

            // =========================================================
            // VUELTO EXCLUSIVO PARA PAGOS EN EFECTIVO
            // =========================================================

                decimal diferencia =
            recibido - totalVenta;

                decimal propinaTarjeta = 0m;

                decimal vueltoEfectivo = esEfectivo
                ? diferencia
                : 0m;
            // =================================================
            // GUARDAR IMPORTES HISTÓRICOS CORREGIDOS
            // =================================================

            var completedRecord = new CompletedSaleRecord
            {
                Date = DateTime.Now,

                DocType = docType,

                SerieCorrelativo = serieCorrelativo,

                DocNumber = docNumber,

                ClientName = clientName,

                PaymentMethod = metodoPago,

                // Importe original de los productos.

                GrossAmount = _activeSession.GrossAmount,

                // Descuento aplicado al momento de la venta.

                DiscountPercent = _activeSession.DiscountPercent,

                DiscountAmount = _activeSession.DiscountAmount,

                // Impuesto realmente aplicado.

                IgvPercent = _activeSession.IgvPercent,

                TaxableBase = _activeSession.TaxableBase,

                TaxAmount = _activeSession.TaxAmount,

                // Total final sin duplicar el IGV.

                Total = _activeSession.CachedTotal,

                TipAmount = propinaTarjeta,

                IsClosedInShift = false,

                SoldItems = _activeSession.Items
                    .Select(i => new CartItem
                    {
                        ProductId = i.ProductId,
                        Name = i.Name,
                        UnitPrice = i.UnitPrice,
                        Quantity = i.Quantity
                    })
                    .ToList()
            };

            // ================= GUARDAR E INCREMENTAR =================

            bool saved = CommitState(() =>
            {
                _completedSales.Add(completedRecord);

                checked
                {
                    if (docType == "Boleta")
                    {
                        _correlativoBoleta++;
                    }
                    else if (docType == "Factura")
                    {
                        _correlativoFactura++;
                    }
                    else if (docType == InternalType)
                    {
                        _correlativoInterno++;
                    }
                }
            });

            if (!saved)
                return;

            _lastGeneratedSerieCorrelativo =
                serieCorrelativo;

            // ================= GENERAR TICKET =================

            string modalidad =
                _activeSession.IsTakeaway
                ? "PARA LLEVAR"
                : "CONSUMO EN LOCAL";

            var sb = new StringBuilder();

            sb.AppendLine("==========================================");
            sb.AppendLine("         CAFETERÍA DE MAMÁ OLI");
            sb.AppendLine("          Cusco - Cusco - Perú");
            sb.AppendLine("==========================================");

            if (docType == InternalType)
            {
                sb.AppendLine("           VENTA INTERNA");
                sb.AppendLine("           SIN VALOR FISCAL");

                TxtReceiptTitle.Text =
                    "Venta Interna Registrada";
            }
            else if (docType == "Boleta")
            {
                sb.AppendLine("       BOLETA - REGISTRO LOCAL");

                TxtReceiptTitle.Text =
                    "Boleta Registrada";
            }
            else
            {
                sb.AppendLine("       FACTURA - REGISTRO LOCAL");

                TxtReceiptTitle.Text =
                    "Factura Registrada";
            }

            if (_demoMode)
            {
                sb.AppendLine(
                    "    DEMOSTRACIÓN - DATOS FICTICIOS");
            }
            else
            {
                sb.AppendLine(
                    "   NO ACREDITA EMISIÓN ELECTRÓNICA SUNAT");
            }

            sb.AppendLine(
                $"Serie y N°: {serieCorrelativo}");

            sb.AppendLine(
                $"Fecha: {completedRecord.Date:dd/MM/yyyy HH:mm:ss}");

            sb.AppendLine(
                $"Modalidad: {modalidad}");

            sb.AppendLine(
                $"Tipo de Pago: {metodoPago.ToUpper()}");

            sb.AppendLine("------------------------------------------");

            if (docType == "Factura")
            {
                sb.AppendLine(
                    $"Razón Social: {clientName}");

                sb.AppendLine(
                    $"RUC: {docNumber}");
            }
            else
            {
                sb.AppendLine(
                    $"Cliente: {clientName}");

                sb.AppendLine(
                    $"DNI: {docNumber}");
            }

            if (!string.IsNullOrWhiteSpace(clientAddress))
            {
                sb.AppendLine(
                    $"Dirección: {clientAddress}");
            }

            sb.AppendLine("------------------------------------------");
            sb.AppendLine("CANT  DESCRIPCIÓN                IMPORTE");
            sb.AppendLine("------------------------------------------");

            foreach (var item in completedRecord.SoldItems)
            {
                string prodName =
                    item.Name.Length > 22
                    ? item.Name.Substring(0, 22)
                    : item.Name.PadRight(22);

                sb.AppendLine(
                    $"{item.Quantity,3}   {prodName}   " +
                    $"S/{item.LineTotal,6:F2}");
            }

            sb.AppendLine("------------------------------------------");

            // ================= IMPORTES CORREGIDOS =================

            sb.AppendLine(
                $"Importe bruto: S/ {completedRecord.GrossAmount:F2}");

            sb.AppendLine(
                $"Descuento ({completedRecord.DiscountPercent:0.##}%): " +
                $"S/ {completedRecord.DiscountAmount:F2}");

            sb.AppendLine(
                $"Base imponible: S/ {completedRecord.TaxableBase:F2}");

            sb.AppendLine(
                $"IGV incluido ({completedRecord.IgvPercent:0.##}%): " +
                $"S/ {completedRecord.TaxAmount:F2}");

            sb.AppendLine(
                $"Total Consumo: S/ {completedRecord.Total:F2}");

            if (propinaTarjeta > 0)
            {
                sb.AppendLine(
                    $"Propina (Tarjeta): S/ {propinaTarjeta:F2}");

                sb.AppendLine(
                    $"TOTAL COBRADO: S/ " +
                    $"{completedRecord.GrandTotal:F2}");
            }
            else
            {
                sb.AppendLine(
                    $"TOTAL COBRADO: S/ " +
                    $"{_activeSession.CachedTotal:F2}");

                if (vueltoEfectivo > 0)
                {
                    sb.AppendLine(
                        $"Vuelto Entregado: S/ {vueltoEfectivo:F2}");
                }
            }

            sb.AppendLine("==========================================");
            sb.AppendLine("   ¡Gracias por su preferencia en Mamá Oli!");
            sb.AppendLine("==========================================");

            TxtInvoiceDocumentContent.Text =
                sb.ToString();

            ModalCheckoutOverlay.Visibility =
                Visibility.Collapsed;

            ModalInvoicePreviewOverlay.Visibility =
                Visibility.Visible;

            if (_saleSessions.Count > 1)
            {
                _saleSessions.Remove(_activeSession);

                SwitchToSession(_saleSessions.First());
            }
            else
            {
                ResetCurrentSessionForNewSale();
            }

            UpdateSessionHeaderUI();
        }

        // =====================================================
        // IMPRESIÓN Y EXPORTACIÓN DEL TICKET
        // =====================================================

        private void BtnPrintOrExportPdf_Click(
            object sender, RoutedEventArgs e)
        {
            PrintDialog printDialog = new PrintDialog();

            if (printDialog.ShowDialog() == true)
            {
                printDialog.PrintVisual(
                    PrintableReceiptArea,
                    $"Registro_{_lastGeneratedSerieCorrelativo}");
            }
        }

        private void BtnExportTxtTicket_Click(
            object sender, RoutedEventArgs e)
        {
            var saveDialog = new SaveFileDialog
            {
                FileName =
                    $"Registro_{_lastGeneratedSerieCorrelativo}.txt",

                Filter =
                    "Archivo de Texto (*.txt)|*.txt"
            };

            if (saveDialog.ShowDialog() == true)
            {
                try
                {
                    File.WriteAllText(
                        saveDialog.FileName,
                        TxtInvoiceDocumentContent.Text,
                        Encoding.UTF8);

                    MessageBox.Show(
                        "Registro guardado correctamente.",
                        "Exportación Exitosa",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "No se pudo guardar el registro.\n" +
                        ex.Message);
                }
            }
        }

        private void BtnCloseInvoicePreview_Click(
            object sender, RoutedEventArgs e)
        {
            ModalInvoicePreviewOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // CANCELAR ORDEN
        // =====================================================

        private void BtnCancelOrder_Click(
            object sender, RoutedEventArgs e)
        {
            ResetCurrentSessionForNewSale();
        }

        private void ResetCurrentSessionForNewSale()
        {
            _activeSession.Items.Clear();

            _activeSession.DiscountPercent = 0;
            _activeSession.IsTakeaway = false;
            _activeSession.ComprobanteType = "Boleta";

            _activeSession.FacturaRuc = string.Empty;
            _activeSession.FacturaRazonSocial = string.Empty;
            _activeSession.FacturaDireccion = string.Empty;

            _activeSession.Customer =
                CreateDefaultCustomer();

            TxtDiscount.Text = "0";

            UpdateSessionHeaderUI();
            RecalculateTotals();

            SessionsListBox.Items.Refresh();
            TakeawaySessionsListBox.Items.Refresh();
        }

        // =====================================================
        // PANEL DE GERENCIA
        // =====================================================

        private void BtnOpenGerenciaModal_Click(
            object sender, RoutedEventArgs e)
        {
            if (!_stateReady)
            {
                MessageBox.Show("Caja y reportes están pendientes de integración con SQLite.");
                return;
            }
            TxtGerenciaSeriesPreview.Text =
                $"Boleta: {_serieBoleta} • " +
                $"Factura: {_serieFactura} • " +
                $"Interna: {_serieInterna}";

            ModalGerenciaOverlay.Visibility =
                Visibility.Visible;
        }

        private void BtnCloseGerenciaModal_Click(
            object sender, RoutedEventArgs e)
        {
            ModalGerenciaOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // INGRESOS Y EGRESOS DE CAJA
        // =====================================================

        private void BtnOpenCashMovementFromGerencia_Click(
            object sender, RoutedEventArgs e)
        {
            RbCashIngreso.IsChecked = true;

            TxtCashMoveAmount.Text = string.Empty;
            TxtCashMoveReason.Text = string.Empty;

            ModalCashMovementOverlay.Visibility =
                Visibility.Visible;

            TxtCashMoveAmount.Focus();
        }

        private void BtnCloseCashMovementModal_Click(
            object sender, RoutedEventArgs e)
        {
            ModalCashMovementOverlay.Visibility =
                Visibility.Collapsed;
        }

        private void BtnSaveCashMovement_Click(
            object sender, RoutedEventArgs e)
        {
            if (!decimal.TryParse(
                TxtCashMoveAmount.Text.Replace(",", "."),
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out decimal amount) || amount <= 0)
            {
                MessageBox.Show(
                    "Ingrese un monto válido mayor a S/ 0.00.",
                    "Validación de Caja",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                TxtCashMoveAmount.Focus();
                return;
            }

            string reason =
                TxtCashMoveReason.Text.Trim();

            if (string.IsNullOrWhiteSpace(reason))
            {
                MessageBox.Show(
                    "Ingrese el motivo del movimiento de efectivo.",
                    "Validación de Caja",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                TxtCashMoveReason.Focus();
                return;
            }

            bool isIngreso =
                RbCashIngreso.IsChecked == true;

            if (!CommitState(() =>
            {
                _currentShiftCashMovements.Add(
                    new CashMovementRecord
                    {
                        Timestamp = DateTime.Now,
                        IsIngreso = isIngreso,
                        Amount = amount,
                        Reason = reason
                    });
            }))
            {
                return;
            }

            TxtCashMoveAmount.Text = string.Empty;
            TxtCashMoveReason.Text = string.Empty;

            MessageBox.Show(
                $"{(isIngreso ? "Ingreso" : "Egreso")} " +
                $"de S/ {amount:F2} registrado correctamente.",
                "Movimiento Registrado",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        // =====================================================
        // CIERRE DE CAJA
        // =====================================================

        private void BtnOpenCashCloseFromGerencia_Click(
            object sender, RoutedEventArgs e)
        {
            var openSales = _completedSales
                .Where(s => !s.IsClosedInShift)
                .ToList();

            decimal efectivoVentas = openSales
                .Where(s => s.PaymentMethod == "Efectivo")
                .Sum(s => s.Total);

            decimal yapeVentas = openSales
                .Where(s => s.PaymentMethod == "Yape / Plin")
                .Sum(s => s.Total);

            decimal tarjetaVentas = openSales
                .Where(s => s.PaymentMethod == "Tarjeta")
                .Sum(s => s.Total);

            decimal propinasTarjeta =
                openSales.Sum(s => s.TipAmount);

            decimal totalVentasYPropinas =
                openSales.Sum(s => s.GrandTotal);

            decimal totalIngreso =
                _currentShiftCashMovements
                    .Where(m => m.IsIngreso)
                    .Sum(m => m.Amount);

            decimal totalEgreso =
                _currentShiftCashMovements
                    .Where(m => !m.IsIngreso)
                    .Sum(m => m.Amount);

            decimal efectivoFinalGaveta =
                efectivoVentas +
                totalIngreso -
                totalEgreso;

            int cantidadInternas =
                openSales.Count(s =>
                    s.DocType == InternalType);

            TxtCashCloseShiftInfo.Text =
                $"Turno #{_shiftCounter} • " +
                $"Cajero: {TxtLoggedUserName.Text} • " +
                $"Ventas: {openSales.Count} • " +
                $"Internas: {cantidadInternas}";

            TxtCloseEfectivo.Text =
                $"S/ {efectivoVentas:F2}";

            TxtCloseYape.Text =
                $"S/ {yapeVentas:F2}";

            TxtCloseTarjeta.Text =
                $"S/ {tarjetaVentas:F2}";

            TxtClosePropinas.Text =
                $"S/ {propinasTarjeta:F2}";

            TxtCloseTotalVentas.Text =
                $"S/ {totalVentasYPropinas:F2}";

            TxtCloseMontoIngreso.Text =
                $"S/ {totalIngreso:F2}";

            TxtCloseMontoEgreso.Text =
                $"S/ {totalEgreso:F2}";

            TxtCloseEfectivoGaveta.Text =
                $"S/ {efectivoFinalGaveta:F2}";

            ModalCashCloseOverlay.Visibility =
                Visibility.Visible;
        }

        private void BtnCloseCashCloseModal_Click(
            object sender, RoutedEventArgs e)
        {
            ModalCashCloseOverlay.Visibility =
                Visibility.Collapsed;
        }

        private void BtnConfirmarCierreCaja_Click(
            object sender, RoutedEventArgs e)
        {
            var openSales = _completedSales
                .Where(s => !s.IsClosedInShift)
                .ToList();

            decimal efectivoVentas = openSales
                .Where(s => s.PaymentMethod == "Efectivo")
                .Sum(s => s.Total);

            decimal totalVentas =
                openSales.Sum(s => s.Total);

            decimal totalTips =
                openSales.Sum(s => s.TipAmount);

            decimal totalIngreso =
                _currentShiftCashMovements
                    .Where(m => m.IsIngreso)
                    .Sum(m => m.Amount);

            decimal totalEgreso =
                _currentShiftCashMovements
                    .Where(m => !m.IsIngreso)
                    .Sum(m => m.Amount);

            decimal efectivoFinalGaveta =
                efectivoVentas +
                totalIngreso -
                totalEgreso;

            if (!CommitState(() =>
            {
                _shiftCloseHistory.Add(
                    new ShiftCloseRecord
                    {
                        ShiftNumber = _shiftCounter++,
                        CashierName = TxtLoggedUserName.Text,
                        ClosedAt = DateTime.Now,
                        TotalSales = totalVentas,
                        TotalTips = totalTips,
                        CashIn = totalIngreso,
                        CashOut = totalEgreso,
                        FinalDrawer = efectivoFinalGaveta
                    });

                foreach (var sale in openSales)
                {
                    sale.IsClosedInShift = true;
                }

                _currentShiftCashMovements.Clear();
            }))
            {
                return;
            }

            MessageBox.Show(
                $"Cierre de Caja del Turno #{_shiftCounter - 1} " +
                "guardado correctamente.\n\n" +
                $"Ventas: S/ {totalVentas:F2}\n" +
                $"Propinas: S/ {totalTips:F2}\n" +
                $"Efectivo Final: S/ {efectivoFinalGaveta:F2}",
                "Cierre de Caja Completado",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            ModalCashCloseOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // CONFIGURACIÓN DE SERIES
        // =====================================================

        private void BtnOpenSeriesConfigFromGerencia_Click(
            object sender, RoutedEventArgs e)
        {
            TxtConfigSerieBoleta.Text = _serieBoleta;

            TxtConfigCorrBoleta.Text =
                _correlativoBoleta.ToString();

            TxtConfigSerieFactura.Text = _serieFactura;

            TxtConfigCorrFactura.Text =
                _correlativoFactura.ToString();

            ModalSeriesConfigOverlay.Visibility =
                Visibility.Visible;
        }

        private void BtnCloseSeriesConfigModal_Click(
            object sender, RoutedEventArgs e)
        {
            ModalSeriesConfigOverlay.Visibility =
                Visibility.Collapsed;
        }

        private void BtnSaveSeriesConfig_Click(
            object sender, RoutedEventArgs e)
        {
            string sBol =
                TxtConfigSerieBoleta.Text.Trim().ToUpper();

            string sFac =
                TxtConfigSerieFactura.Text.Trim().ToUpper();

            if (!Regex.IsMatch(sBol, @"^B\d{3}$"))
            {
                MessageBox.Show(
                    "La serie de Boleta debe comenzar con B " +
                    "seguida de 3 números. Ejemplo: B001.");

                TxtConfigSerieBoleta.Focus();
                return;
            }

            if (!Regex.IsMatch(sFac, @"^F\d{3}$"))
            {
                MessageBox.Show(
                    "La serie de Factura debe comenzar con F " +
                    "seguida de 3 números. Ejemplo: F001.");

                TxtConfigSerieFactura.Focus();
                return;
            }

            if (!int.TryParse(
                TxtConfigCorrBoleta.Text.Trim(),
                out int corrBol) || corrBol < 1 ||

                !int.TryParse(
                TxtConfigCorrFactura.Text.Trim(),
                out int corrFac) || corrFac < 1)
            {
                MessageBox.Show(
                    "Ingrese correlativos mayores o iguales a 1.");

                return;
            }

            if (corrBol < NextAfterHistory(sBol) ||
                corrFac < NextAfterHistory(sFac) ||

                (sBol == _serieBoleta &&
                 corrBol < _correlativoBoleta) ||

                (sFac == _serieFactura &&
                 corrFac < _correlativoFactura))
            {
                MessageBox.Show(
                    "No se puede retroceder a una numeración " +
                    "ya registrada o reservada.",
                    "Validación de Correlativos",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            if (!CommitState(() =>
            {
                _serieBoleta = sBol;
                _correlativoBoleta = corrBol;

                _serieFactura = sFac;
                _correlativoFactura = corrFac;
            }))
            {
                return;
            }

            TxtGerenciaSeriesPreview.Text =
                $"Boleta: {_serieBoleta} • " +
                $"Factura: {_serieFactura} • " +
                $"Interna: {_serieInterna}";

            UpdateSessionHeaderUI();

            MessageBox.Show(
                "Series actualizadas correctamente.\n\n" +
                $"Boleta: {_serieBoleta}-{_correlativoBoleta:D6}\n" +
                $"Factura: {_serieFactura}-{_correlativoFactura:D6}\n" +
                $"Venta Interna: {_serieInterna}-{_correlativoInterno:D6}",
                "Configuración Guardada",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            ModalSeriesConfigOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // FILTROS DE FECHAS PARA REPORTES
        // =====================================================

        private bool FechaEnRango(
            DateTime fecha,
            DateTime? desde,
            DateTime? hasta)
        {
            return (!desde.HasValue ||
                    fecha.Date >= desde.Value.Date)
                &&
                   (!hasta.HasValue ||
                    fecha.Date <= hasta.Value.Date);
        }

        private IEnumerable<CompletedSaleRecord>
            ObtenerVentasFiltradas(
                DateTime? desde,
                DateTime? hasta)
        {
            return _completedSales.Where(s =>
                FechaEnRango(s.Date, desde, hasta));
        }

        // =====================================================
        // GENERAR BARRA DE FILTROS
        // =====================================================

        private void ConfigurarFiltroFechas(
            DataGrid tabla,
            Action<DateTime?, DateTime?> actualizar)
        {
            if (_filtrosReportes.TryGetValue(
                tabla, out var filtroExistente))
            {
                filtroExistente();
                return;
            }

            if (tabla.Parent is not Grid contenedor)
            {
                MessageBox.Show(
                    "No se pudo crear el filtro de fechas.");

                actualizar(DateTime.Today, DateTime.Today);
                return;
            }

            int fila = Grid.GetRow(tabla);
            int columna = Grid.GetColumn(tabla);
            int filas = Grid.GetRowSpan(tabla);
            int columnas = Grid.GetColumnSpan(tabla);

            var panelPrincipal = new DockPanel
            {
                LastChildFill = true
            };

            Grid.SetRow(panelPrincipal, fila);
            Grid.SetColumn(panelPrincipal, columna);
            Grid.SetRowSpan(panelPrincipal, filas);
            Grid.SetColumnSpan(panelPrincipal, columnas);

            contenedor.Children.Remove(tabla);
            contenedor.Children.Add(panelPrincipal);

            var barraFiltros = new Border
            {
                Background = CrearColor("#FEF2F2"),
                BorderBrush = CrearColor("#FECACA"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10)
            };

            DockPanel.SetDock(barraFiltros, Dock.Top);

            var contenido = new StackPanel();

            barraFiltros.Child = contenido;

            var titulo = new TextBlock
            {
                Text = "📅 FILTRAR REPORTE POR FECHAS",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = CrearColor("#B91C1C"),
                Margin = new Thickness(0, 0, 0, 6)
            };

            contenido.Children.Add(titulo);

            var controles = new WrapPanel
            {
                Orientation = Orientation.Horizontal
            };

            contenido.Children.Add(controles);

            // ================= CALENDARIOS =================

            var fechaDesde = new DatePicker
            {
                Width = 130,
                Height = 32,
                SelectedDate = DateTime.Today,
                SelectedDateFormat = DatePickerFormat.Short,

                Language =
                    System.Windows.Markup.XmlLanguage
                    .GetLanguage("es-PE")
            };

            var fechaHasta = new DatePicker
            {
                Width = 130,
                Height = 32,
                SelectedDate = DateTime.Today,
                SelectedDateFormat = DatePickerFormat.Short,

                Language =
                    System.Windows.Markup.XmlLanguage
                    .GetLanguage("es-PE")
            };

            void AgregarCampo(
                string etiqueta,
                DatePicker campo)
            {
                var grupo = new StackPanel
                {
                    Margin = new Thickness(0, 0, 10, 5)
                };

                grupo.Children.Add(new TextBlock
                {
                    Text = etiqueta,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 4)
                });

                grupo.Children.Add(campo);
                controles.Children.Add(grupo);
            }

            AgregarCampo("Fecha desde", fechaDesde);
            AgregarCampo("Fecha hasta", fechaHasta);

            DateTime? desdeAplicado = DateTime.Today;
            DateTime? hastaAplicado = DateTime.Today;

            var txtResultado = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Foreground = CrearColor("#6B7280"),
                Margin = new Thickness(0, 4, 0, 0)
            };

            contenido.Children.Add(txtResultado);

            void RefrescarReporte()
            {
                actualizar(
                    desdeAplicado,
                    hastaAplicado);

                string desdeTexto =
                    desdeAplicado.HasValue
                    ? desdeAplicado.Value.ToString("dd/MM/yyyy")
                    : "Inicio del historial";

                string hastaTexto =
                    hastaAplicado.HasValue
                    ? hastaAplicado.Value.ToString("dd/MM/yyyy")
                    : "Fin del historial";

                string periodoArchivo;

                if (!desdeAplicado.HasValue &&
                    !hastaAplicado.HasValue)
                {
                    periodoArchivo = "Todo";
                }
                else
                {
                    periodoArchivo =
                        (desdeAplicado?.ToString("yyyyMMdd") ?? "Inicio")
                        + "_al_" +
                        (hastaAplicado?.ToString("yyyyMMdd") ?? "Fin");
                }

                _periodosReportes[tabla] =
                    periodoArchivo;

                txtResultado.Text =
                    $"Período: {desdeTexto} - {hastaTexto}" +
                    $"   |   Registros encontrados: {tabla.Items.Count}";

                if (tabla.Items.Count > 0)
                {
                    tabla.ScrollIntoView(tabla.Items[0]);
                }
                else
                {
                    txtResultado.Text +=
                        "   |   No existen registros para estas fechas.";
                }
            }

            void AplicarFiltro()
            {
                DateTime? desde = fechaDesde.SelectedDate;
                DateTime? hasta = fechaHasta.SelectedDate;

                if (desde.HasValue &&
                    hasta.HasValue &&
                    desde.Value.Date > hasta.Value.Date)
                {
                    MessageBox.Show(
                        "La fecha inicial no puede ser mayor " +
                        "que la fecha final.",
                        "Validación de Fechas",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                desdeAplicado = desde;
                hastaAplicado = hasta;

                RefrescarReporte();
            }

            void MoverFecha(int dias)
            {
                try
                {
                    DateTime? nuevaDesde = desdeAplicado;
                    DateTime? nuevaHasta = hastaAplicado;

                    if (!nuevaDesde.HasValue &&
                        !nuevaHasta.HasValue)
                    {
                        nuevaDesde = DateTime.Today;
                        nuevaHasta = DateTime.Today;
                    }

                    DateTime? destinoDesde =
                        nuevaDesde?.AddDays(dias);

                    DateTime? destinoHasta =
                        nuevaHasta?.AddDays(dias);

                    fechaDesde.SelectedDate = destinoDesde;
                    fechaHasta.SelectedDate = destinoHasta;

                    AplicarFiltro();
                }
                catch (ArgumentOutOfRangeException)
                {
                    MessageBox.Show(
                        "No se puede avanzar o retroceder más.");
                }
            }

            void AgregarBoton(
                string texto,
                Action accion,
                bool principal = false)
            {
                var boton = new Button
                {
                    Content = texto,
                    Height = 32,
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 15, 6, 5),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Cursor = Cursors.Hand
                };

                string estilo = principal
                    ? "RedButtonStyle"
                    : "OutlineRedButtonStyle";

                if (TryFindResource(estilo) is Style buttonStyle)
                {
                    boton.Style = buttonStyle;
                }

                boton.Click += (s, e) => accion();

                controles.Children.Add(boton);
            }

            AgregarBoton(
                "◀ Anterior",
                () => MoverFecha(-1));

            AgregarBoton(
                "Hoy",
                () =>
                {
                    fechaDesde.SelectedDate = DateTime.Today;
                    fechaHasta.SelectedDate = DateTime.Today;
                    AplicarFiltro();
                });

            AgregarBoton(
                "Siguiente ▶",
                () => MoverFecha(1));

            AgregarBoton(
                "7 días",
                () =>
                {
                    fechaDesde.SelectedDate =
                        DateTime.Today.AddDays(-6);

                    fechaHasta.SelectedDate =
                        DateTime.Today;

                    AplicarFiltro();
                });

            AgregarBoton(
                "Este mes",
                () =>
                {
                    fechaDesde.SelectedDate =
                        new DateTime(
                            DateTime.Today.Year,
                            DateTime.Today.Month,
                            1);

                    fechaHasta.SelectedDate =
                        DateTime.Today;

                    AplicarFiltro();
                });

            AgregarBoton(
                "Todo",
                () =>
                {
                    fechaDesde.SelectedDate = null;
                    fechaHasta.SelectedDate = null;
                    AplicarFiltro();
                });

            AgregarBoton(
                "🔍 Filtrar",
                AplicarFiltro,
                true);

            fechaDesde.DateValidationError += (s, e) =>
            {
                e.ThrowException = false;

                MessageBox.Show(
                    "Ingrese una fecha inicial válida.",
                    "Validación de Fecha",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            };

            fechaHasta.DateValidationError += (s, e) =>
            {
                e.ThrowException = false;

                MessageBox.Show(
                    "Ingrese una fecha final válida.",
                    "Validación de Fecha",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            };

            tabla.CanUserAddRows = false;

            tabla.EnableRowVirtualization = true;
            tabla.EnableColumnVirtualization = true;

            ScrollViewer.SetVerticalScrollBarVisibility(
                tabla,
                ScrollBarVisibility.Auto);

            ScrollViewer.SetHorizontalScrollBarVisibility(
                tabla,
                ScrollBarVisibility.Auto);

            panelPrincipal.Children.Add(barraFiltros);
            panelPrincipal.Children.Add(tabla);

            _filtrosReportes.Add(
                tabla,
                RefrescarReporte);

            RefrescarReporte();
        }

        private string ObtenerPeriodoArchivo(DataGrid tabla)
        {
            if (_periodosReportes.TryGetValue(
                tabla, out string? periodo))
            {
                return periodo;
            }

            return DateTime.Today.ToString("yyyyMMdd");
        }

        // =====================================================
        // REPORTE DE BOLETAS Y FACTURAS
        // =====================================================

        private void BtnOpenWinRepComprobantes_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepComprobantesOverlay.Visibility =
                Visibility.Visible;

            ConfigurarFiltroFechas(
                DgComprobantes,
                ActualizarReporteComprobantes);
        }

        private void ActualizarReporteComprobantes(
            DateTime? desde,
            DateTime? hasta)
        {
            var comprobantes =
                ObtenerVentasFiltradas(desde, hasta)
                    .Where(s =>
                        s.DocType == "Boleta" ||
                        s.DocType == "Factura")
                    .OrderByDescending(s => s.Date)
                    .ToList();

            DgComprobantes.ItemsSource =
                comprobantes;

            decimal totalBoletas = comprobantes
                .Where(s => s.DocType == "Boleta")
                .Sum(s => s.GrandTotal);

            decimal totalFacturas = comprobantes
                .Where(s => s.DocType == "Factura")
                .Sum(s => s.GrandTotal);

            decimal totalPropinas =
                comprobantes.Sum(s => s.TipAmount);

            decimal totalGeneral =
                totalBoletas + totalFacturas;

            TxtGerenciaTotalBoletas.Text =
                $"S/ {totalBoletas:F2}";

            TxtGerenciaTotalFacturas.Text =
                $"S/ {totalFacturas:F2}";

            TxtGerenciaTotalPropinas.Text =
                $"S/ {totalPropinas:F2}";

            TxtGerenciaTotalGeneral.Text =
                $"S/ {totalGeneral:F2}";
        }

        private void BtnCloseWinRepComprobantes_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepComprobantesOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // REPORTE DE VENTAS INTERNAS
        // =====================================================

        private void BtnOpenWinRepInternas_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepInternasOverlay.Visibility =
                Visibility.Visible;

            ConfigurarFiltroFechas(
                DgInternas,
                ActualizarReporteInternas);
        }

        private void ActualizarReporteInternas(
            DateTime? desde,
            DateTime? hasta)
        {
            var rows =
                ObtenerVentasFiltradas(desde, hasta)
                    .Where(s => s.DocType == InternalType)
                    .OrderByDescending(s => s.Date)
                    .ToList();

            DgInternas.ItemsSource = rows;

            TxtInternasCantidad.Text =
                rows.Count.ToString();

            TxtInternasConsumo.Text =
                $"S/ {rows.Sum(s => s.Total):F2}";

            TxtInternasPropinas.Text =
                $"S/ {rows.Sum(s => s.TipAmount):F2}";

            TxtInternasTotal.Text =
                $"S/ {rows.Sum(s => s.GrandTotal):F2}";
        }

        private void BtnCloseWinRepInternas_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepInternasOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // REPORTE DE PRODUCTOS VENDIDOS
        // =====================================================

        private void BtnOpenWinRepProductos_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepProductosOverlay.Visibility =
                Visibility.Visible;

            ConfigurarFiltroFechas(
                DgProductosRanking,
                ActualizarReporteProductos);
        }

        private void ActualizarReporteProductos(
            DateTime? desde,
            DateTime? hasta)
        {
            var ventas =
                ObtenerVentasFiltradas(desde, hasta);

            var ranking = ventas
                .SelectMany(s => s.SoldItems)
                .GroupBy(i => i.Name)
                .Select(g => new ProductSalesRankingItem
                {
                    ProductName = g.Key,

                    TotalQuantity =
                        g.Sum(x => x.Quantity),

                    TotalRevenue =
                        g.Sum(x => x.LineTotal)
                })
                .OrderByDescending(x => x.TotalQuantity)
                .ThenByDescending(x => x.TotalRevenue)
                .Select((item, index) =>
                {
                    item.Rank = $"#{index + 1}";
                    return item;
                })
                .ToList();

            DgProductosRanking.ItemsSource = ranking;
        }

        private void BtnCloseWinRepProductos_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepProductosOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // REPORTE DE CIERRES DE CAJA
        // =====================================================

        private void BtnOpenWinRepCierres_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepCierresOverlay.Visibility =
                Visibility.Visible;

            ConfigurarFiltroFechas(
                DgCierresTurno,
                ActualizarReporteCierres);
        }

        private void ActualizarReporteCierres(
            DateTime? desde,
            DateTime? hasta)
        {
            var cierres = _shiftCloseHistory
                .Where(c =>
                    FechaEnRango(
                        c.ClosedAt,
                        desde,
                        hasta))
                .OrderByDescending(c => c.ClosedAt)
                .ToList();

            DgCierresTurno.ItemsSource = cierres;
        }

        private void BtnCloseWinRepCierres_Click(
            object sender, RoutedEventArgs e)
        {
            ModalWinRepCierresOverlay.Visibility =
                Visibility.Collapsed;
        }

        // =====================================================
        // PERSISTENCIA DE DATOS LOCALES
        // =====================================================

        public class SalesState
        {
            public string Boleta { get; set; } = "B001";

            public string Factura { get; set; } = "F001";

            public int NextBoleta { get; set; } = 1;

            public int NextFactura { get; set; } = 1;

            public int NextInterna { get; set; } = 1;

            public int NextShift { get; set; } = 1;

            public List<CompletedSaleRecord> Sales { get; set; }
                = new List<CompletedSaleRecord>();

            public List<CashMovementRecord> Movements { get; set; }
                = new List<CashMovementRecord>();

            public List<ShiftCloseRecord> Closures { get; set; }
                = new List<ShiftCloseRecord>();
        }

        private SalesState CaptureState()
        {
            return new SalesState
            {
                Boleta = _serieBoleta,
                Factura = _serieFactura,
                NextBoleta = _correlativoBoleta,
                NextFactura = _correlativoFactura,
                NextInterna = _correlativoInterno,
                NextShift = _shiftCounter,
                Sales = _completedSales.ToList(),
                Movements = _currentShiftCashMovements.ToList(),
                Closures = _shiftCloseHistory.ToList()
            };
        }

        private void RestoreState(SalesState state)
        {
            _serieBoleta = state.Boleta;
            _serieFactura = state.Factura;

            _correlativoBoleta = state.NextBoleta;
            _correlativoFactura = state.NextFactura;
            _correlativoInterno = state.NextInterna;

            _shiftCounter = state.NextShift;

            _completedSales.Clear();

            foreach (var sale in state.Sales)
            {
                _completedSales.Add(sale);
            }

            _currentShiftCashMovements.Clear();

            foreach (var movement in state.Movements)
            {
                _currentShiftCashMovements.Add(movement);
            }

            _shiftCloseHistory.Clear();

            foreach (var closure in state.Closures)
            {
                _shiftCloseHistory.Add(closure);
            }

            _correlativoBoleta = Math.Max(
                _correlativoBoleta,
                NextAfterHistory(_serieBoleta));

            _correlativoFactura = Math.Max(
                _correlativoFactura,
                NextAfterHistory(_serieFactura));

            _correlativoInterno = Math.Max(
                _correlativoInterno,
                NextAfterHistory(_serieInterna));

            if (_shiftCloseHistory.Count > 0)
            {
                _shiftCounter = Math.Max(
                    _shiftCounter,
                    checked(
                        _shiftCloseHistory.Max(
                            s => s.ShiftNumber) + 1));
            }
        }

        // =====================================================
        // RECUPERAR CORRELATIVOS
        // =====================================================

        private int NextAfterHistory(string serie)
        {
            int max = 0;

            foreach (var sale in _completedSales)
            {
                if (sale.SerieCorrelativo.StartsWith(
                    serie + "-",
                    StringComparison.Ordinal))
                {
                    string numberText =
                        sale.SerieCorrelativo.Substring(
                            serie.Length + 1);

                    if (int.TryParse(
                        numberText,
                        out int number))
                    {
                        max = Math.Max(max, number);
                    }
                }
            }

            return checked(max + 1);
        }

        // =====================================================
        // GUARDAR ARCHIVO JSON
        // =====================================================

        private void SaveState()
        {
            string temporaryPath =
                StatePath + ".tmp";

            string json =
                JsonSerializer.Serialize(
                    CaptureState(),
                    StateOptions);

            File.WriteAllText(
                temporaryPath,
                json);

            if (File.Exists(StatePath))
            {
                File.Replace(
                    temporaryPath,
                    StatePath,
                    StatePath + ".bak");
            }
            else
            {
                File.Move(
                    temporaryPath,
                    StatePath);
            }
        }

        // =====================================================
        // CARGAR HISTORIAL
        // =====================================================

        private void LoadSalesState()
        {
            try
            {
                Directory.CreateDirectory(
                    Path.GetDirectoryName(StatePath)!);

                _stateLock = new FileStream(
                    StatePath + ".lock",
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);

                Closed += (s, e) =>
                    _stateLock?.Dispose();

                if (_demoMode)
                {
                    Title +=
                        " | DEMOSTRACIÓN - DATOS FICTICIOS";
                }

                if (File.Exists(StatePath))
                {
                    string json =
                        File.ReadAllText(StatePath);

                    var state =
                        JsonSerializer.Deserialize<SalesState>(
                            json,
                            StateOptions);

                    if (state == null)
                    {
                        throw new InvalidDataException(
                            "El historial se encuentra vacío.");
                    }

                    if (state.Sales
                        .GroupBy(s => s.SerieCorrelativo)
                        .Any(g => g.Count() > 1))
                    {
                        throw new InvalidDataException(
                            "Se encontraron correlativos duplicados.");
                    }

                    RestoreState(state);
                }
                else
                {
                    if (_demoMode)
                    {
                        SeedDemoSales();
                    }

                    SaveState();
                }

                _stateReady = true;
            }
            catch (Exception ex)
            {
                _stateReady = false;

                MessageBox.Show(
                    "No se pudo cargar el historial de ventas.\n\n" +
                    "Se bloquearán los registros para evitar duplicidades.\n\n" +
                    ex.Message,
                    "Error de Almacenamiento",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private bool CommitState(Action change)
        {
            if (!_stateReady)
            {
                MessageBox.Show(
                    "El historial no está disponible. " +
                    "No se registró ningún cambio.");

                return false;
            }

            string? before = null;

            try
            {
                before = JsonSerializer.Serialize(
                    CaptureState(),
                    StateOptions);

                change();
                SaveState();

                return true;
            }
            catch (Exception ex)
            {
                if (before != null)
                {
                    try
                    {
                        var previous =
                            JsonSerializer.Deserialize<SalesState>(
                                before,
                                StateOptions);

                        if (previous != null)
                        {
                            RestoreState(previous);
                        }
                        else
                        {
                            _stateReady = false;
                        }
                    }
                    catch
                    {
                        _stateReady = false;
                    }
                }

                MessageBox.Show(
                    "No se pudo guardar el registro.\n\n" +
                    ex.Message,
                    "Error de Almacenamiento",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);

                return false;
            }
        }

        // =====================================================
        // DATOS FICTICIOS DEL 23 AL 28 DE NOVIEMBRE DE 2026
        // CORREGIDOS CON IGV INCLUIDO
        // =====================================================

        private void SeedDemoSales()
        {
            string[] types =
            {
                "Boleta",
                "Factura",
                InternalType,
                "Boleta",
                "Boleta",
                "Factura",
                InternalType,
                "Boleta"
            };

            string[] methods =
            {
                "Efectivo",
                "Tarjeta",
                "Yape / Plin"
            };

            string[] customers =
            {
                "Cliente Demo María",
                "Cliente Demo Carlos",
                "Cliente Demo Lucía",
                "Cliente Demo Jorge",
                "Cliente Demo Ana",
                "Cliente Demo Luis",
                "Cliente Demo Valeria",
                "Cliente Demo Diego"
            };

            for (int day = 23; day <= 28; day++)
            {
                for (int i = 0; i < types.Length; i++)
                {
                    string type = types[i];

                    string number;

                    if (type == "Boleta")
                    {
                        number =
                            $"{_serieBoleta}-{_correlativoBoleta++:D6}";
                    }
                    else if (type == "Factura")
                    {
                        number =
                            $"{_serieFactura}-{_correlativoFactura++:D6}";
                    }
                    else
                    {
                        number =
                            $"{_serieInterna}-{_correlativoInterno++:D6}";
                    }

                    var items = new List<CartItem>();

                    var products = new[]
                    {
                        _allProducts[
                            (day + i) % _allProducts.Count],

                        _allProducts[
                            (day + i + 3) % _allProducts.Count]
                    };

                    foreach (var product in products)
                    {
                        items.Add(new CartItem
                        {
                            ProductId = product.Id,
                            Name = product.Name,
                            UnitPrice = product.Price,
                            Quantity = 1 + (i % 2)
                        });
                    }

                    // Precios finales con IGV incluido.

                    decimal subtotal = Moneda(
                        items.Sum(v => v.LineTotal));

                    const decimal tasaDemo = 18m;

                    decimal baseImponible = Moneda(
                        subtotal /
                        (1m + tasaDemo / 100m));

                    decimal igv =
                        subtotal - baseImponible;

                    string method =
                        methods[
                            (day + i) % methods.Length];

                    decimal tip =
                        method == "Tarjeta" && i % 2 == 0
                        ? 2m
                        : 0m;

                    string customerName =
                        type == "Factura"
                        ? $"EMPRESA DEMO {day}-{i + 1}"
                        : customers[i];

                    _completedSales.Add(
                        new CompletedSaleRecord
                        {
                            Date = new DateTime(
                                2026, 11, day, 9, 0, 0)
                                .AddMinutes(i * 25),

                            DocType = type,

                            SerieCorrelativo = number,

                            DocNumber = "DEMO",

                            ClientName = customerName,

                            PaymentMethod = method,

                            GrossAmount = subtotal,

                            DiscountPercent = 0m,

                            DiscountAmount = 0m,

                            IgvPercent = tasaDemo,

                            TaxableBase = baseImponible,

                            TaxAmount = igv,

                            // No volver a sumar el IGV.

                            Total = subtotal,

                            TipAmount = tip,

                            SoldItems = items,

                            IsClosedInShift = day < 28
                        });
                }

                if (day < 28)
                {
                    var daily = _completedSales
                        .Where(s =>
                            s.Date.Date ==
                            new DateTime(2026, 11, day))
                        .ToList();

                    _shiftCloseHistory.Add(
                        new ShiftCloseRecord
                        {
                            ShiftNumber = _shiftCounter++,

                            CashierName = "Cajero DEMO",

                            ClosedAt = new DateTime(
                                2026, 11, day, 13, 0, 0),

                            TotalSales =
                                daily.Sum(s => s.Total),

                            TotalTips =
                                daily.Sum(s => s.TipAmount),

                            CashIn = 0m,

                            CashOut = 0m,

                            FinalDrawer = daily
                                .Where(s =>
                                    s.PaymentMethod == "Efectivo")
                                .Sum(s => s.Total)
                        });
                }
            }
        }

        // =====================================================
        // EXPORTAR BOLETAS Y FACTURAS FILTRADAS
        // =====================================================

        private void BtnExportComprobantes_Click(
            object sender, RoutedEventArgs e)
        {
            var registros = DgComprobantes.Items
                .OfType<CompletedSaleRecord>()
                .ToList();

            if (registros.Count == 0)
            {
                MessageBox.Show(
                    "No existen comprobantes para exportar " +
                    "en las fechas seleccionadas.",
                    "Exportar Excel",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            ExportSales(
                "Boletas_Facturas_" +
                ObtenerPeriodoArchivo(DgComprobantes),

                registros);
        }

        // =====================================================
        // EXPORTAR VENTAS INTERNAS FILTRADAS
        // =====================================================

        private void BtnExportInternas_Click(
            object sender, RoutedEventArgs e)
        {
            var registros = DgInternas.Items
                .OfType<CompletedSaleRecord>()
                .ToList();

            if (registros.Count == 0)
            {
                MessageBox.Show(
                    "No existen ventas internas para exportar " +
                    "en las fechas seleccionadas.",
                    "Exportar Excel",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            ExportSales(
                "Ventas_Internas_" +
                ObtenerPeriodoArchivo(DgInternas),

                registros);
        }

        // =====================================================
        // EXPORTACIÓN CON DESGLOSE HISTÓRICO DEL IGV
        // =====================================================

        private void ExportSales(
            string name,
            IEnumerable<CompletedSaleRecord> sales)
        {
            var rows = sales
                .OrderByDescending(s => s.Date)
                .ToList();

            string[] headers =
            {
                "Fecha y Hora",
                "Tipo de Registro",
                "Serie y Correlativo",
                "Documento",
                "Cliente",
                "Método de Pago",
                "Importe bruto PEN",
                "Descuento %",
                "Descuento PEN",
                "IGV %",
                "Base imponible PEN",
                "IGV incluido PEN",
                "Consumo PEN",
                "Propina PEN",
                "Total PEN",
                "Ambiente"
            };

            var data = rows.Select(s => new object[]
            {
                s.Date.ToString("dd/MM/yyyy HH:mm:ss"),

                s.DocType,

                s.SerieCorrelativo,

                s.DocNumber,

                s.ClientName,

                s.PaymentMethod,

                (object?)s.GrossAmount ?? string.Empty,

                (object?)s.DiscountPercent ?? string.Empty,

                (object?)s.DiscountAmount ?? string.Empty,

                (object?)s.IgvPercent ?? string.Empty,

                (object?)s.TaxableBase ?? string.Empty,

                (object?)s.TaxAmount ?? string.Empty,

                s.Total,

                s.TipAmount,

                s.GrandTotal,

                _demoMode ? "DEMO" : "LOCAL"
            });

            ExportExcel(
                name,
                headers,
                data);
        }

        // =====================================================
        // EXPORTAR PRODUCTOS
        // =====================================================

        private void BtnExportProductos_Click(
            object sender, RoutedEventArgs e)
        {
            var registros = DgProductosRanking.Items
                .OfType<ProductSalesRankingItem>()
                .ToList();

            if (registros.Count == 0)
            {
                MessageBox.Show(
                    "No existen productos vendidos " +
                    "en las fechas seleccionadas.",
                    "Exportar Excel",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            string[] headers =
            {
                "Puesto",
                "Producto",
                "Cantidad Vendida",
                "Importe Bruto PEN"
            };

            var data = registros.Select(r => new object[]
            {
                r.Rank,
                r.ProductName,
                r.TotalQuantity,
                r.TotalRevenue
            });

            ExportExcel(
                "Reporte_Productos_" +
                ObtenerPeriodoArchivo(DgProductosRanking),

                headers,

                data);
        }

        // =====================================================
        // EXPORTAR CIERRES DE CAJA
        // =====================================================

        private void BtnExportCierres_Click(
            object sender, RoutedEventArgs e)
        {
            var registros = DgCierresTurno.Items
                .OfType<ShiftCloseRecord>()
                .ToList();

            if (registros.Count == 0)
            {
                MessageBox.Show(
                    "No existen cierres de caja " +
                    "en las fechas seleccionadas.",
                    "Exportar Excel",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            string[] headers =
            {
                "Turno",
                "Cajero",
                "Fecha y Hora",
                "Total Ventas PEN",
                "Propinas PEN",
                "Ingresos PEN",
                "Egresos PEN",
                "Efectivo Final PEN"
            };

            var data = registros.Select(s => new object[]
            {
                s.ShiftNumber,
                s.CashierName,
                s.ClosedAt.ToString("dd/MM/yyyy HH:mm:ss"),
                s.TotalSales,
                s.TotalTips,
                s.CashIn,
                s.CashOut,
                s.FinalDrawer
            });

            ExportExcel(
                "Reporte_Cierre_Caja_" +
                ObtenerPeriodoArchivo(DgCierresTurno),

                headers,

                data);
        }

        // =====================================================
        // GENERADOR DE ARCHIVOS EXCEL XLSX
        // =====================================================

        private void ExportExcel(
            string name,
            string[] headers,
            IEnumerable<object[]> data)
        {
            var dialog = new SaveFileDialog
            {
                Filter =
                    "Archivo Excel (*.xlsx)|*.xlsx",

                DefaultExt = ".xlsx",

                AddExtension = true,

                FileName =
                    (_demoMode ? "DEMO_" : "") +
                    name + ".xlsx"
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                XNamespace ns =
                    "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

                XNamespace rel =
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

                XNamespace pkg =
                    "http://schemas.openxmlformats.org/package/2006/relationships";

                XNamespace ct =
                    "http://schemas.openxmlformats.org/package/2006/content-types";

                var sheetData =
                    new XElement(ns + "sheetData");

                int rowNumber = 0;

                var allRows = new[]
                {
                    headers.Cast<object>().ToArray()
                }.Concat(data);

                foreach (var row in allRows)
                {
                    rowNumber++;

                    var element = new XElement(
                        ns + "row",
                        new XAttribute("r", rowNumber));

                    for (int col = 0; col < row.Length; col++)
                    {
                        object value = row[col];

                        string cellReference =
                            ObtenerColumnaExcel(col + 1) +
                            rowNumber;

                        var cell = new XElement(
                            ns + "c",

                            new XAttribute(
                                "r",
                                cellReference));

                        if (value is decimal ||
                            value is int ||
                            value is double)
                        {
                            cell.Add(
                                new XElement(
                                    ns + "v",

                                    Convert.ToString(
                                        value,
                                        CultureInfo.InvariantCulture)));
                        }
                        else
                        {
                            cell.Add(
                                new XAttribute(
                                    "t",
                                    "inlineStr"),

                                new XElement(
                                    ns + "is",

                                    new XElement(
                                        ns + "t",

                                        Convert.ToString(value)
                                        ?? string.Empty)));
                        }

                        element.Add(cell);
                    }

                    sheetData.Add(element);
                }

                using (var stream = new FileStream(
                    dialog.FileName,
                    FileMode.Create))

                using (var archive = new ZipArchive(
                    stream,
                    ZipArchiveMode.Create))
                {
                    void Part(
                        string path,
                        XElement xml)
                    {
                        using var s =
                            archive.CreateEntry(path).Open();

                        new XDocument(xml).Save(s);
                    }

                    XElement Relationship(
                        string id,
                        string kind,
                        string target)
                    {
                        return new XElement(
                            pkg + "Relationship",

                            new XAttribute("Id", id),

                            new XAttribute(
                                "Type",
                                rel.NamespaceName + "/" + kind),

                            new XAttribute("Target", target));
                    }

                    Part(
                        "[Content_Types].xml",

                        new XElement(
                            ct + "Types",

                            new XElement(
                                ct + "Default",

                                new XAttribute(
                                    "Extension", "rels"),

                                new XAttribute(
                                    "ContentType",
                                    "application/vnd.openxmlformats-package.relationships+xml")),

                            new XElement(
                                ct + "Default",

                                new XAttribute(
                                    "Extension", "xml"),

                                new XAttribute(
                                    "ContentType",
                                    "application/xml")),

                            new XElement(
                                ct + "Override",

                                new XAttribute(
                                    "PartName",
                                    "/xl/workbook.xml"),

                                new XAttribute(
                                    "ContentType",
                                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),

                            new XElement(
                                ct + "Override",

                                new XAttribute(
                                    "PartName",
                                    "/xl/worksheets/sheet1.xml"),

                                new XAttribute(
                                    "ContentType",
                                    "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))
                        ));

                    Part(
                        "_rels/.rels",

                        new XElement(
                            pkg + "Relationships",

                            Relationship(
                                "rId1",
                                "officeDocument",
                                "xl/workbook.xml")));

                    var sheetDefinition = new XElement(
                        ns + "sheet",

                        new XAttribute(
                            "name",
                            _demoMode ? "DEMO" : "Reporte"),

                        new XAttribute(
                            "sheetId", "1"),

                        new XAttribute(
                            rel + "id", "rId1"));

                    var workbook = new XElement(
                        ns + "workbook",

                        new XAttribute(
                            XNamespace.Xmlns + "r",
                            rel.NamespaceName),

                        new XElement(
                            ns + "sheets",
                            sheetDefinition));

                    Part(
                        "xl/workbook.xml",
                        workbook);

                    Part(
                        "xl/_rels/workbook.xml.rels",

                        new XElement(
                            pkg + "Relationships",

                            Relationship(
                                "rId1",
                                "worksheet",
                                "worksheets/sheet1.xml")));

                    var columns = new XElement(
                        ns + "cols",

                        new XElement(
                            ns + "col",

                            new XAttribute("min", 1),

                            new XAttribute(
                                "max",
                                headers.Length),

                            new XAttribute(
                                "width", 24),

                            new XAttribute(
                                "customWidth", 1)));

                    string ultimaColumna =
                        ObtenerColumnaExcel(headers.Length);

                    var autoFilter = new XElement(
                        ns + "autoFilter",

                        new XAttribute(
                            "ref",
                            "A1:" +
                            ultimaColumna +
                            rowNumber));

                    var sheetViews = new XElement(
                        ns + "sheetViews",

                        new XElement(
                            ns + "sheetView",

                            new XAttribute(
                                "workbookViewId", 0),

                            new XElement(
                                ns + "pane",

                                new XAttribute(
                                    "ySplit", 1),

                                new XAttribute(
                                    "topLeftCell", "A2"),

                                new XAttribute(
                                    "activePane", "bottomLeft"),

                                new XAttribute(
                                    "state", "frozen"))));

                    var worksheet = new XElement(
                        ns + "worksheet",

                        sheetViews,

                        columns,

                        sheetData,

                        autoFilter);

                    Part(
                        "xl/worksheets/sheet1.xml",

                        worksheet);
                }

                MessageBox.Show(
                    "Reporte Excel generado correctamente.\n\n" +
                    $"Registros exportados: {rowNumber - 1}\n\n" +
                    $"Archivo: {dialog.FileName}",
                    "Exportación Exitosa",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "No se pudo exportar el reporte.\n\n" +
                    ex.Message,
                    "Error de Exportación",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private string ObtenerColumnaExcel(int numero)
        {
            string columna = string.Empty;

            while (numero > 0)
            {
                numero--;

                columna =
                    (char)('A' + (numero % 26)) +
                    columna;

                numero /= 26;
            }

            return columna;
        }
    }

    // =========================================================
    // MODELOS DE DATOS
    // =========================================================

    // ================= PRODUCTO =================

    public class Product
    {
        public int Id { get; set; }

        public string Name { get; set; }
            = string.Empty;

        public decimal Price { get; set; }

        public string Category { get; set; }
            = string.Empty;

        public string Icon { get; set; }
            = "☕";

        public bool IsActive { get; set; }
            = true;

        public string PriceFormatted =>
            $"S/ {Price:F2}";

        public double CardOpacity =>
            IsActive ? 1.0 : 0.55;

        public string StatusBadgeText =>
            IsActive ? "ACTIVO" : "INACTIVO";

        public Brush StatusBadgeBg => IsActive

            ? new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    "#D1FAE5"))

            : new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    "#E5E7EB"));

        public Brush StatusBadgeFg => IsActive

            ? new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    "#065F46"))

            : new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    "#374151"));
    }

    // ================= CARRITO =================

    public class CartItem : INotifyPropertyChanged
    {
        private int _quantity;

        public int ProductId { get; set; }

        public string Name { get; set; }
            = string.Empty;

        public decimal UnitPrice { get; set; }

        public int Quantity
        {
            get => _quantity;

            set
            {
                _quantity = value;

                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(
                        nameof(Quantity)));

                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(
                        nameof(LineTotal)));

                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(
                        nameof(LineTotalFormatted)));
            }
        }

        public decimal LineTotal =>
            UnitPrice * Quantity;

        public string LineTotalFormatted =>
            $"S/ {LineTotal:F2}";

        public event PropertyChangedEventHandler?
            PropertyChanged;
    }

    // ================= CLIENTE =================

    public class Customer
    {
        public string FullName { get; set; }
            = string.Empty;

        public string Dni { get; set; }
            = string.Empty;

        public string Phone { get; set; }
            = string.Empty;

        public string Address { get; set; }
            = string.Empty;

        public string Email { get; set; }
            = string.Empty;
    }

    // =========================================================
    // SESIÓN DE VENTA
    // NUEVAS PROPIEDADES PARA IGV Y DESCUENTOS
    // =========================================================

    public class SaleSession
    {
        public int SessionId { get; set; }

        public bool IsTakeaway { get; set; }
            = false;

        public Customer Customer { get; set; }
            = new Customer();

        public ObservableCollection<CartItem> Items { get; set; }
            = new ObservableCollection<CartItem>();

        public decimal DiscountPercent { get; set; }
            = 0m;

        public decimal IgvPercent { get; set; }
            = 18m;

        // Importe bruto de los productos.

        public decimal GrossAmount { get; set; }

        // Importe del descuento aplicado.

        public decimal DiscountAmount { get; set; }

        // Base imponible sin impuesto.

        public decimal TaxableBase { get; set; }

        // Importe del IGV incluido.

        public decimal TaxAmount { get; set; }

        // Total final de la venta.

        public decimal CachedTotal { get; set; }
            = 0m;

        public string ComprobanteType { get; set; }
            = "Boleta";

        public string FacturaRuc { get; set; }
            = string.Empty;

        public string FacturaRazonSocial { get; set; }
            = string.Empty;

        public string FacturaDireccion { get; set; }
            = string.Empty;

        public string SessionTitle =>
            IsTakeaway
            ? $"🛵 Para Llevar #{SessionId}"
            : $"☕ Venta #{SessionId}";

        public string CustomerSummary =>
            $"{Customer.FullName} (DNI: {Customer.Dni})";

        public string ItemsCountText =>
            $"{Items.Sum(i => i.Quantity)} ítems • " +
            $"{ComprobanteType} • Tel: {Customer.Phone}";

        public string SessionTotalFormatted =>
            $"S/ {CachedTotal:F2}";
    }

    // =========================================================
    // HISTORIAL DE VENTAS
    // CONSERVAR IMPORTES Y DESCUENTOS APLICADOS
    // =========================================================

    public class CompletedSaleRecord
    {
        public DateTime Date { get; set; }

        public string DocType { get; set; }
            = "Boleta";

        public string SerieCorrelativo { get; set; }
            = string.Empty;

        public string DocNumber { get; set; }
            = string.Empty;

        public string ClientName { get; set; }
            = string.Empty;

        public string PaymentMethod { get; set; }
            = "Efectivo";

        // Los registros anteriores conservan sus importes.
        // Null significa que no existe un desglose histórico.

        public decimal? GrossAmount { get; set; }

        public decimal? DiscountPercent { get; set; }

        public decimal? DiscountAmount { get; set; }

        public decimal? IgvPercent { get; set; }

        public decimal? TaxableBase { get; set; }

        public decimal? TaxAmount { get; set; }

        public decimal Total { get; set; }

        public decimal TipAmount { get; set; }
            = 0m;

        public bool IsClosedInShift { get; set; }
            = false;

        public List<CartItem> SoldItems { get; set; }
            = new List<CartItem>();

        public decimal GrandTotal =>
            Total + TipAmount;

        public string DateFormatted =>
            Date.ToString("dd/MM/yyyy HH:mm");

        public string TotalFormatted =>
            $"S/ {Total:F2}";

        public string TipFormatted =>
            $"S/ {TipAmount:F2}";

        public string GrandTotalFormatted =>
            $"S/ {GrandTotal:F2}";
    }

    // ================= MOVIMIENTOS DE CAJA =================

    public class CashMovementRecord
    {
        public DateTime Timestamp { get; set; }

        public bool IsIngreso { get; set; }

        public decimal Amount { get; set; }

        public string Reason { get; set; }
            = string.Empty;

        public string SummaryText =>
            $"{(IsIngreso ? "📥 Ingreso" : "📤 Egreso")} " +
            $"({Timestamp:HH:mm}): {Reason}";

        public string AmountFormatted =>
            $"{(IsIngreso ? "+" : "-")} S/ {Amount:F2}";

        public Brush AmountColor => IsIngreso

            ? new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    "#059669"))

            : new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    "#DC2626"));
    }

    // ================= RANKING DE PRODUCTOS =================

    public class ProductSalesRankingItem
    {
        public string Rank { get; set; }
            = string.Empty;

        public string ProductName { get; set; }
            = string.Empty;

        public int TotalQuantity { get; set; }

        public decimal TotalRevenue { get; set; }

        public string TotalRevenueFormatted =>
            $"S/ {TotalRevenue:F2}";
    }

    // ================= HISTORIAL DE CIERRES =================

    public class ShiftCloseRecord
    {
        public int ShiftNumber { get; set; }

        public string CashierName { get; set; }
            = string.Empty;

        public DateTime ClosedAt { get; set; }

        public decimal TotalSales { get; set; }

        public decimal TotalTips { get; set; }

        public decimal CashIn { get; set; }

        public decimal CashOut { get; set; }

        public decimal FinalDrawer { get; set; }

        public string ShiftTitle =>
            $"Turno #{ShiftNumber}";

        public string ClosedAtFormatted =>
            ClosedAt.ToString("dd/MM/yyyy HH:mm");

        public string TotalSalesFormatted =>
            $"S/ {TotalSales:F2}";

        public string TotalTipsFormatted =>
            $"S/ {TotalTips:F2}";

        public string CashInFormatted =>
            $"S/ {CashIn:F2}";

        public string CashOutFormatted =>
            $"S/ {CashOut:F2}";

        public string FinalDrawerFormatted =>
            $"S/ {FinalDrawer:F2}";
    }
}