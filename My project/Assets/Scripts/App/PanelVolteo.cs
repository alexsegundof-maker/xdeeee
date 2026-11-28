using System;
using System.Globalization;
using Composta.Core;
using Composta.Core.Lotes;
using Composta.Core.Seguridad;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Composta.App
{
    // Registro de volteos del lote (Control Manual): formulario arriba (fecha, riego, material seco, nota)
    // y, debajo, todos los volteos con acciones para corregirlos o eliminarlos. Cada cambio queda en la auditoría.
    // Los volteos alimentan las recomendaciones («llevas N días sin voltear»), la fase estimada
    // (una bajada de temperatura justo después de voltear no se toma como enfriamiento) y las gráficas.
    public sealed class PanelVolteo : MonoBehaviour
    {
        const int MaxFilas = 400;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        GestorLotes gestor;
        RectTransform raiz;
        Text txtTitulo, txtResumen, txtModo, txtMensaje, txtRiego, txtSeco;
        Image fondoRiego, fondoSeco;
        InputField campoFecha, campoNota;
        Button btnGuardar, btnCancelarEdicion;
        ListaDesplazable lista;
        bool conRiego, conSeco, layoutCompacto;
        string idEditando;                       // null = registrar uno nuevo

        public bool Abierto => raiz != null && raiz.gameObject.activeSelf;

        public void Abrir(GestorLotes g)
        {
            var l = g?.LoteActual;
            if (l == null || l.Modo != ModoLote.Manual) return;
            Asegurar();
            Desuscribir();
            gestor = g;
            gestor.AlCambiarRegistros += Refrescar;
            gestor.AlCambiarLote += AlCambiarLote;
            raiz.gameObject.SetActive(true);
            GuardiaEntrada.Bloquear(this);
            LimpiarFormulario();
            Refrescar(l);
            lista.IrAlInicio();
        }

        public void Cerrar()
        {
            if (raiz == null) return;
            raiz.gameObject.SetActive(false);
            GuardiaEntrada.Liberar(this);
            Desuscribir();
        }

        void Desuscribir()
        {
            if (gestor == null) return;
            gestor.AlCambiarRegistros -= Refrescar;
            gestor.AlCambiarLote -= AlCambiarLote;
        }

        void OnEnable() => AdaptadorPantalla.AlCambiar += AlCambiarPantalla;
        void OnDisable() => AdaptadorPantalla.AlCambiar -= AlCambiarPantalla;

        void OnDestroy()
        {
            Desuscribir();
            GuardiaEntrada.Liberar(this);
        }

        void AlCambiarPantalla()
        {
            if (Abierto && layoutCompacto != AdaptadorPantalla.Compacto) Refrescar(gestor?.LoteActual);
        }

        void AlCambiarLote(Lote l)
        {
            if (l == null || l.Modo != ModoLote.Manual) Cerrar();
            else Refrescar(l);
        }

        void Update()
        {
            if (!Abierto || Notificador.DialogoAbierto) return;
            var k = Keyboard.current;
            if (k == null) return;
            if (k.escapeKey.wasPressedThisFrame) { if (idEditando != null) { LimpiarFormulario(); Refrescar(gestor?.LoteActual); } else Cerrar(); }
            else if ((k.enterKey.wasPressedThisFrame || k.numpadEnterKey.wasPressedThisFrame) && btnGuardar.interactable) Guardar();
        }

        // ---------------- Formulario ----------------
        void MarcarRiego(bool v)
        {
            conRiego = v;
            fondoRiego.color = v ? Tema.ConAlfa(Tema.Exito, 0.30f) : Tema.SuperficieAlta;
            txtRiego.text = (v ? "✔  " : "○  ") + "También regué";
            txtRiego.color = v ? Tema.TextoPrimario : Tema.TextoSecundario;
        }

        void MarcarSeco(bool v)
        {
            conSeco = v;
            fondoSeco.color = v ? Tema.ConAlfa(Tema.Exito, 0.30f) : Tema.SuperficieAlta;
            txtSeco.text = (v ? "✔  " : "○  ") + "También agregué material seco";
            txtSeco.color = v ? Tema.TextoPrimario : Tema.TextoSecundario;
        }

        void LimpiarFormulario()
        {
            idEditando = null;
            campoFecha.text = ""; campoNota.text = ""; txtMensaje.text = "";
            MarcarRiego(false); MarcarSeco(false);
            txtModo.text = "<b>Registrar volteo</b>";
            UIFabrica.Etiqueta(btnGuardar).text = "Registrar volteo";
            btnCancelarEdicion.gameObject.SetActive(false);
            ActualizarBotonGuardar();
            Avisar();
        }

        void CargarParaEditar(VolteoCampo v)
        {
            if (gestor == null) return;
            idEditando = v.Id;
            campoFecha.text = ValidadorFechaMedicion.Formatear(v.FechaUtc, gestor.Zona);
            campoNota.text = v.Nota ?? "";
            MarcarRiego(v.ConRiego); MarcarSeco(v.ConMaterialSeco);
            txtModo.text = "<b>Corregir volteo</b> del " + ValidadorFechaMedicion.Formatear(v.FechaUtc, gestor.Zona);
            UIFabrica.Etiqueta(btnGuardar).text = "Guardar cambios";
            btnCancelarEdicion.gameObject.SetActive(true);
            ActualizarBotonGuardar();
            txtMensaje.text = "";
            Avisar();
            UIFabrica.Enfocar(campoFecha);
        }

        void ActualizarBotonGuardar()
        {
            var l = gestor?.LoteActual;
            bool activo = l != null && l.Estado == EstadoLote.Activo;
            btnGuardar.interactable = activo && gestor.Puede(idEditando == null ? Permiso.RegistrarInformes : Permiso.EditarRegistros);
        }

        // Aviso en vivo: fecha inválida o volteo repetido (no bloquea el registro)
        void Avisar()
        {
            if (gestor == null || txtMensaje == null) return;
            if (!ValidadorFechaMedicion.Validar(campoFecha.text, gestor.Zona, gestor.AhoraUtc, out _, out string err))
            {
                txtMensaje.color = UIFabrica.ColError;
                txtMensaje.text = err;
                return;
            }
            string aviso = gestor.AvisoVolteo(campoFecha.text, idEditando);
            txtMensaje.color = Tema.Aviso;
            txtMensaje.text = aviso ?? "";
        }

        void Guardar()
        {
            if (gestor == null) return;
            string msg;
            bool ok = idEditando == null
                ? gestor.RegistrarVolteo(campoFecha.text, conRiego, conSeco, campoNota.text, out msg)
                : gestor.ActualizarVolteo(idEditando, campoFecha.text, conRiego, conSeco, campoNota.text, out msg);
            if (!ok) { txtMensaje.color = UIFabrica.ColError; txtMensaje.text = msg; return; }
            Notificador.Mostrar(msg, TipoMensaje.Exito);
            LimpiarFormulario();
            Refrescar(gestor.LoteActual);
        }

        // ---------------- Lista ----------------
        void Refrescar(Lote l)
        {
            if (raiz == null || !Abierto) return;
            lista.Limpiar();
            layoutCompacto = AdaptadorPantalla.Compacto;
            if (l == null || gestor == null) { txtResumen.text = "No hay un lote abierto."; return; }

            bool activo = l.Estado == EstadoLote.Activo;
            bool puedeEditar = gestor.Puede(Permiso.EditarRegistros) && activo;
            txtTitulo.text = "Volteos · " + UIFabrica.SinRich(l.Nombre);

            var volteos = EditorLote.VolteosOrdenados(l);
            if (idEditando != null && !volteos.Exists(v => v.Id == idEditando)) LimpiarFormulario();
            ActualizarBotonGuardar();
            if (volteos.Count == 0) txtResumen.text = "Sin volteos registrados.";
            else
            {
                double dias = (gestor.AhoraUtc - new DateTime(volteos[volteos.Count - 1].FechaUtc, DateTimeKind.Utc)).TotalDays;
                txtResumen.text = string.Format(C, "{0} {1} · el último fue {2}", volteos.Count, volteos.Count == 1 ? "volteo" : "volteos",
                                                dias < 1 ? "hoy" : dias < 2 ? "hace 1 día" : "hace " + Math.Floor(dias).ToString("0", C) + " días");
            }
            if (!activo) txtResumen.text += " · el lote ya no está activo: solo consulta";

            if (volteos.Count == 0)
            {
                lista.Aviso("Todavía no hay volteos. Cada vez que revuelvas la composta, regístralo arriba: " +
                            "así la app sabe cuándo toca el siguiente y no confunde la bajada de temperatura con enfriamiento.", 100f);
                return;
            }
            var zona = gestor.Zona;
            int n = 0;
            for (int i = volteos.Count - 1; i >= 0 && n < MaxFilas; i--, n++)
                Fila(volteos[i], i > 0 ? volteos[i - 1] : null, zona, puedeEditar);
            if (volteos.Count > MaxFilas) lista.Aviso($"Se muestran los {MaxFilas} más recientes. El archivo exportado incluye todos.", 60f);
        }

        void Fila(VolteoCampo v, VolteoCampo anterior, TimeZoneInfo zona, bool editable)
        {
            float alto = layoutCompacto ? 160f : 74f;
            var fila = lista.Fila(alto, v.Id == idEditando ? Tema.ConAlfa(Tema.AcentoManual, 0.25f) : Tema.SuperficieAlta);
            string tenue = Tema.HexDe(Tema.TextoTenue);

            string principal = "<b>" + ValidadorFechaMedicion.Formatear(v.FechaUtc, zona) + "</b>";
            if (v.ConRiego) principal += "   · con riego";
            if (v.ConMaterialSeco) principal += "   · con material seco";
            string detalle = anterior != null
                ? new TimeSpan(v.FechaUtc - anterior.FechaUtc).TotalDays.ToString("0.#", C) + " días después del anterior"
                : "primer volteo";
            detalle += " · registró " + UIFabrica.SinRich(v.Usuario);
            if (!string.IsNullOrEmpty(v.EditadoPor))
                detalle += $" · corregido por {UIFabrica.SinRich(v.EditadoPor)} el {ValidadorFechaMedicion.Formatear(v.EditadoUtc, zona)}";
            if (!string.IsNullOrEmpty(v.Nota)) detalle += " · <i>" + UIFabrica.SinRich(v.Nota) + "</i>";

            var txt = UIFabrica.Texto(fila, "Texto", layoutCompacto ? new Vector2(0f, 0.42f) : Vector2.zero,
                                      layoutCompacto ? Vector2.one : new Vector2(editable ? 0.70f : 1f, 1f),
                                      Tema.TxtPequeno + 2, TextAnchor.MiddleLeft, Tema.TextoPrimario);
            txt.text = principal + $"\n<size={Tema.TxtPequeno - 1}><color={tenue}>{detalle}</color></size>";
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Truncate;

            if (!editable) return;
            var copia = v;
            var editar = UIFabrica.Boton(fila, "Editar", layoutCompacto ? new Vector2(0.02f, 0.07f) : new Vector2(0.71f, 0.16f),
                                         layoutCompacto ? new Vector2(0.49f, 0.39f) : new Vector2(0.845f, 0.84f), 17, Tema.BotonNeutro,
                                         () => { CargarParaEditar(copia); Refrescar(gestor?.LoteActual); });
            var eliminar = UIFabrica.Boton(fila, "Eliminar", layoutCompacto ? new Vector2(0.51f, 0.07f) : new Vector2(0.855f, 0.16f),
                                           layoutCompacto ? new Vector2(0.98f, 0.39f) : new Vector2(0.99f, 0.84f), 17, Tema.BotonPeligro,
                                           () => ConfirmarEliminar(copia));
            foreach (var b in new[] { editar, eliminar })
            {
                var e = UIFabrica.Etiqueta(b);
                e.resizeTextForBestFit = true; e.resizeTextMinSize = 11; e.resizeTextMaxSize = 17;
            }
        }

        void ConfirmarEliminar(VolteoCampo v)
        {
            if (gestor == null) return;
            Notificador.Dialogo("¿Eliminar este volteo?",
                "<b>" + ValidadorFechaMedicion.Formatear(v.FechaUtc, gestor.Zona) + "</b>\n\n" +
                "Los días sin voltear, la fase estimada y las recomendaciones se recalcularán sin él. " +
                "La eliminación queda anotada en el historial de cambios del lote.",
                new OpcionDialogo("Cancelar"),
                new OpcionDialogo("Eliminar volteo", () =>
                {
                    bool ok = gestor.EliminarVolteo(v.Id, out string msg);
                    if (ok && v.Id == idEditando) LimpiarFormulario();
                    Notificador.Mostrar(msg, ok ? TipoMensaje.Exito : TipoMensaje.Error);
                }, true));
        }

        void Asegurar()
        {
            if (raiz != null) return;
            raiz = UIFabrica.Canvas("Canvas Volteos", transform, 39);
            UIFabrica.Panel("Velo", raiz, Vector2.zero, Vector2.one, Tema.Velo);
            var w = UIFabrica.Tarjeta("Marco", raiz, new Vector2(0.17f, 0.05f), new Vector2(0.83f, 0.95f));
            Responsivo.En(w, new Vector2(0.01f, 0.005f), new Vector2(0.99f, 0.995f));
            var franja = UIFabrica.Panel("Acento", w, new Vector2(0f, 1f), Vector2.one, Tema.AcentoManual, 3);
            franja.offsetMin = new Vector2(0f, -5f);

            // Cabecera (alto fijo en unidades)
            txtTitulo = UIFabrica.Texto(w, "Titulo", new Vector2(0f, 1f), new Vector2(1f, 1f), Tema.TxtSubtitulo + 2, TextAnchor.MiddleLeft, Tema.TextoPrimario);
            txtTitulo.rectTransform.offsetMin = new Vector2(20f, -66f); txtTitulo.rectTransform.offsetMax = new Vector2(-20f, -12f);
            txtTitulo.fontStyle = FontStyle.Bold;
            txtTitulo.resizeTextForBestFit = true; txtTitulo.resizeTextMinSize = 14; txtTitulo.resizeTextMaxSize = Tema.TxtSubtitulo + 2;
            txtResumen = UIFabrica.Texto(w, "Resumen", new Vector2(0f, 1f), new Vector2(1f, 1f), Tema.TxtPequeno, TextAnchor.MiddleLeft, Tema.TextoSecundario);
            txtResumen.rectTransform.offsetMin = new Vector2(20f, -100f); txtResumen.rectTransform.offsetMax = new Vector2(-20f, -66f);
            txtResumen.resizeTextForBestFit = true; txtResumen.resizeTextMinSize = 10; txtResumen.resizeTextMaxSize = Tema.TxtPequeno;

            // Formulario (alto fijo: ~300 unidades bajo la cabecera)
            var form = UIFabrica.Panel("Formulario", w, new Vector2(0f, 1f), Vector2.one, UIFabrica.ColCampo, Tema.RadioCampo);
            form.offsetMin = new Vector2(16f, -410f); form.offsetMax = new Vector2(-16f, -106f);

            txtModo = UIFabrica.Texto(form, "Modo", new Vector2(0.03f, 0.83f), new Vector2(0.90f, 0.97f), 18, TextAnchor.MiddleLeft, Tema.TextoPrimario);
            var lblFecha = UIFabrica.Texto(form, "LblFecha", new Vector2(0.03f, 0.68f), new Vector2(0.48f, 0.82f), 16, TextAnchor.LowerLeft, Tema.TextoSecundario);
            lblFecha.text = "Fecha y hora (opcional)";
            UIFabrica.IconoJuntoATexto(lblFecha, "Vacía = ahora. Si volteaste antes, escribe dd/mm/aaaa hh:mm. " +
                                                 "No se aceptan fechas futuras ni anteriores al inicio del lote.");
            campoFecha = UIFabrica.Campo(form, "Fecha", new Vector2(0.03f, 0.51f), new Vector2(0.48f, 0.67f), "Ahora", false, 16, 19);
            campoFecha.onValueChanged.AddListener(_ => Avisar());
            UIFabrica.Texto(form, "LblNota", new Vector2(0.52f, 0.68f), new Vector2(0.97f, 0.82f), 16, TextAnchor.LowerLeft, Tema.TextoSecundario).text = "Nota (opcional)";
            campoNota = UIFabrica.Campo(form, "Nota", new Vector2(0.52f, 0.51f), new Vector2(0.97f, 0.67f), "Olor, grumos, bichos…", false, ValidadorAporte.NotaMax, 17);

            var bRiego = UIFabrica.Boton(form, "", new Vector2(0.03f, 0.30f), new Vector2(0.48f, 0.46f), 15, Tema.SuperficieAlta, () => MarcarRiego(!conRiego));
            fondoRiego = bRiego.GetComponent<Image>(); txtRiego = UIFabrica.Etiqueta(bRiego);
            var bSeco = UIFabrica.Boton(form, "", new Vector2(0.52f, 0.30f), new Vector2(0.97f, 0.46f), 15, Tema.SuperficieAlta, () => MarcarSeco(!conSeco));
            fondoSeco = bSeco.GetComponent<Image>(); txtSeco = UIFabrica.Etiqueta(bSeco);
            foreach (var t in new[] { txtRiego, txtSeco }) { t.resizeTextForBestFit = true; t.resizeTextMinSize = 10; t.resizeTextMaxSize = 15; }
            UIFabrica.IconoJuntoATexto(txtModo, "Marca «También regué» si añadiste agua y «material seco» si agregaste hojas, cartón o paja al voltear. " +
                                                "Así la app no te vuelve a pedir que corrijas la humedad hasta la siguiente medición.");

            txtMensaje = UIFabrica.Texto(form, "Mensaje", new Vector2(0.03f, 0.17f), new Vector2(0.97f, 0.29f), 14, TextAnchor.MiddleLeft, UIFabrica.ColError);
            txtMensaje.resizeTextForBestFit = true; txtMensaje.resizeTextMinSize = 10; txtMensaje.resizeTextMaxSize = 14;

            btnCancelarEdicion = UIFabrica.Boton(form, "Cancelar corrección", new Vector2(0.03f, 0.03f), new Vector2(0.38f, 0.16f), 17, Tema.BotonNeutro,
                                                 () => { LimpiarFormulario(); Refrescar(gestor?.LoteActual); });
            btnGuardar = UIFabrica.Boton(form, "Registrar volteo", new Vector2(0.40f, 0.03f), new Vector2(0.97f, 0.16f), 19, Tema.AcentoManual, Guardar);
            UIFabrica.Etiqueta(btnGuardar).color = Tema.Fondo;
            UIFabrica.Etiqueta(btnGuardar).fontStyle = FontStyle.Bold;
            foreach (var b in new[] { btnCancelarEdicion, btnGuardar })
            {
                var e = UIFabrica.Etiqueta(b);
                e.resizeTextForBestFit = true; e.resizeTextMinSize = 11; e.resizeTextMaxSize = 19;
            }

            // Lista: todo el espacio entre el formulario y el pie
            lista = new ListaDesplazable("Lista", w, Vector2.zero, Vector2.one);
            lista.Vista.offsetMin = new Vector2(16f, 84f); lista.Vista.offsetMax = new Vector2(-16f, -418f);

            var pie = UIFabrica.Panel("Pie", w, Vector2.zero, new Vector2(1f, 0f), new Color(0, 0, 0, 0), 0);
            pie.offsetMin = new Vector2(16f, 14f); pie.offsetMax = new Vector2(-16f, 74f);
            UIFabrica.Boton(pie, "Cerrar", new Vector2(0.25f, 0f), new Vector2(0.75f, 1f), 20, Tema.BotonNeutro, Cerrar);
            raiz.gameObject.SetActive(false);
        }
    }
}
