using System;
using System.Globalization;
using System.Text;
using Composta.Core.Textos;

namespace Composta.Core.Lotes
{
    public static class ExportadorCsv
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        static readonly UTF8Encoding Utf8ConBom = new UTF8Encoding(true);

        // Bytes listos para guardar: UTF-8 con BOM, así Excel muestra bien acentos y la ñ al abrir el CSV
        public static byte[] ABytes(string csv)
        {
            var preambulo = Utf8ConBom.GetPreamble();
            var cuerpo = Utf8ConBom.GetBytes(csv ?? "");
            var datos = new byte[preambulo.Length + cuerpo.Length];
            Buffer.BlockCopy(preambulo, 0, datos, 0, preambulo.Length);
            Buffer.BlockCopy(cuerpo, 0, datos, preambulo.Length, cuerpo.Length);
            return datos;
        }

        // Escapa comas, comillas y saltos de línea, y neutraliza "inyección de fórmulas"
        // (una nota que empiece con = + - @ se ejecutaría como fórmula al abrirla en Excel)
        public static string Campo(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            char p = v[0];
            if (p == '=' || p == '+' || p == '-' || p == '@' || p == '\t' || p == '\r') v = "'" + v;
            if (v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0) v = "\"" + v.Replace("\"", "\"\"") + "\"";
            return v;
        }

        static string Fecha(long ticksUtc)
            => ticksUtc <= 0 ? "" : new DateTime(ticksUtc, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm:ss'Z'", C);

        public static string Bitacora(Lote l)
        {
            var sb = new StringBuilder("fecha_utc,tick,dia,usuario,accion,valor,detalle\n");
            foreach (var c in l.Comandos)
                if (c != null) sb.Append(Fecha(c.FechaUtc)).Append(',')
                  .Append(c.Tick.ToString(C)).Append(',')
                  .Append((c.Tick / 24f).ToString("F2", C)).Append(',')
                  .Append(Campo(c.Usuario)).Append(',')
                  .Append(Campo(Nombres.Comando(c.Tipo))).Append(',')
                  .Append(c.Valor.ToString("0.####", C)).Append(',')
                  .Append(Campo(Nombres.DetalleComando(c))).Append('\n');
            return sb.ToString();
        }

        public static string Aportes(Lote l)
        {
            var sb = new StringBuilder("fecha_utc,tick,dia,kg,material,grupo,humedad_pct,carga_inicial,usuario,nota,editado_por,editado_utc\n");
            foreach (var a in l.Aportes)
            {
                if (a == null) continue;
                sb.Append(Fecha(a.FechaUtc)).Append(',')
                  .Append(a.Tick.ToString(C)).Append(',')
                  .Append((a.Tick / 24f).ToString("F2", C)).Append(',')
                  .Append(a.Kg.ToString("F2", C)).Append(',')
                  .Append(Campo(Materiales.NombreDe(a))).Append(',')
                  .Append(Campo(Nombres.Material(Materiales.De(Materiales.Resolver(a)).Grupo))).Append(',')
                  .Append(Materiales.HumedadDe(a).ToString("F1", C)).Append(',')
                  .Append(a.EsCargaInicial ? "sí" : "no").Append(',')
                  .Append(Campo(a.Usuario)).Append(',')
                  .Append(Campo(a.Nota)).Append(',')
                  .Append(Campo(a.EditadoPor)).Append(',')
                  .Append(Fecha(a.EditadoUtc)).Append('\n');
            }
            return sb.ToString();
        }

        // Control Manual: mediciones reales registradas a mano
        public static string Mediciones(Lote l)
        {
            var sb = new StringBuilder("fecha_utc,temperatura_c,humedad_pct,peso_kg,usuario,nota,registrado_utc,editado_por,editado_utc\n");
            foreach (var r in Composta.Core.Campo.AnalisisCampo.Ordenados(l))
                sb.Append(Fecha(r.FechaUtc)).Append(',')
                  .Append(r.Temperatura.ToString("F1", C)).Append(',')
                  .Append(r.Humedad.ToString("F1", C)).Append(',')
                  .Append(r.PesoKg.ToString("F2", C)).Append(',')
                  .Append(Campo(r.Usuario)).Append(',')
                  .Append(Campo(r.Nota)).Append(',')
                  .Append(Fecha(r.RegistradoUtc)).Append(',')
                  .Append(Campo(r.EditadoPor)).Append(',')
                  .Append(Fecha(r.EditadoUtc)).Append('\n');
            return sb.ToString();
        }

        // Volteos registrados a mano (Control Manual)
        public static string Volteos(Lote l)
        {
            var sb = new StringBuilder("fecha_utc,con_riego,litros_agua,con_material_seco,material_seco_kg,material_seco,usuario,nota,registrado_utc,editado_por,editado_utc\n");
            foreach (var v in EditorLote.VolteosOrdenados(l))
            {
                var ap = EditorLote.AporteDe(l, v);
                sb.Append(Fecha(v.FechaUtc)).Append(',')
                  .Append(v.ConRiego ? "sí" : "no").Append(',')
                  .Append(v.LitrosAgua > 0f ? v.LitrosAgua.ToString("0.##", CultureInfo.InvariantCulture) : "").Append(',')
                  .Append(v.ConMaterialSeco ? "sí" : "no").Append(',')
                  .Append(ap != null ? ap.Kg.ToString("0.##", CultureInfo.InvariantCulture) : "").Append(',')
                  .Append(ap != null ? Campo(Materiales.NombreDe(ap)) : "").Append(',')
                  .Append(Campo(v.Usuario)).Append(',')
                  .Append(Campo(v.Nota)).Append(',')
                  .Append(Fecha(v.RegistradoUtc)).Append(',')
                  .Append(Campo(v.EditadoPor)).Append(',')
                  .Append(Fecha(v.EditadoUtc)).Append('\n');
            }
            return sb.ToString();
        }

        // Auditoría: quién creó, corrigió o eliminó cada registro (se exporta aunque esté vacía)
        public static string Cambios(Lote l)
        {
            var sb = new StringBuilder("fecha_utc,usuario,accion,elemento,id_elemento,detalle\n");
            if (l.Cambios == null) return sb.ToString();
            foreach (var c in l.Cambios)
            {
                if (c == null) continue;
                sb.Append(Fecha(c.FechaUtc)).Append(',')
                  .Append(Campo(c.Usuario)).Append(',')
                  .Append(Nombres.Accion(c.Accion)).Append(',')
                  .Append(Nombres.Entidad(c.Entidad)).Append(',')
                  .Append(Campo(c.IdEntidad)).Append(',')
                  .Append(Campo(c.Detalle)).Append('\n');
            }
            return sb.ToString();
        }

        public static string Resumen(Lote l)
        {
            var sb = new StringBuilder("campo,valor\n");
            void Fila(string k, string v) => sb.Append(k).Append(',').Append(Campo(v)).Append('\n');
            Fila("lote", l.Nombre);
            Fila("numero", l.Numero > 0 ? l.Numero.ToString(C) : "");
            Fila("compostera", l.Compostera);
            Fila("demo", l.Demo ? "sí" : "no");
            Fila("id", l.Id);
            Fila("estado", Nombres.Estado(l.Estado));
            Fila("modo", Nombres.Modo(l.Modo));
            Fila("tipo", Nombres.Tipo(l.Tipo));
            Fila("peso_inicial_kg", l.PesoKg.ToString("F1", C));
            Fila("relacion_cn", l.RelacionCN.ToString("F1", C));
            Fila("humedad_inicial", l.HumedadInicial.ToString("F1", C));
            Fila("aislamiento", l.Aislamiento.ToString("F2", C));
            Fila("temp_ambiente", l.TempAmbiente.ToString("F1", C));
            Fila("semilla", l.Semilla.ToString(C));
            Fila("creado_por", l.CreadoPor);
            Fila("creado_utc", Fecha(l.CreadoUtc));
            Fila("dias_simulados", l.DiasSimulados.ToString("F2", C));
            var b = Composta.Core.Campo.BalanceLote.Calcular(l);
            Fila("peso_entrada_total_kg", b.PesoEntradaKg.ToString("F2", C));
            Fila("aportes_total_kg", l.TotalAportadoKg.ToString("F2", C));
            Fila("aportes_registrados", l.NumeroAportaciones.ToString(C));
            Fila("relacion_cn_mezcla", float.IsNaN(b.RelacionCN) ? "" : b.RelacionCN.ToString("F1", C));
            Fila("humedad_mezcla_pct", float.IsNaN(b.HumedadMezclaPct) ? "" : b.HumedadMezclaPct.ToString("F1", C));
            Fila("en_maduracion", l.BloqueadoMaduracion ? "sí" : "no");
            if (l.TieneCosecha)
            {
                var ev = Composta.Core.Campo.EvaluacionCosecha.Evaluar(l);
                Fila("cosecha_utc", Fecha(l.Cosecha.FechaUtc));
                Fila("peso_cosechado_kg", l.Cosecha.PesoKg.ToString("F2", C));
                Fila("rendimiento_pct", ev.RendimientoPct.ToString("F1", C));
                Fila("calidad", ev.Calidad.ToString());
            }
            if (l.Modo == ModoLote.Manual) Fila("mediciones_registradas", (l.Informes?.Count ?? 0).ToString(C));
            if (l.Modo == ModoLote.Manual) Fila("volteos_registrados", EditorLote.VolteosOrdenados(l).Count.ToString(C));
            Fila("cambios_auditados", (l.Cambios?.Count ?? 0).ToString(C));
            return sb.ToString();
        }
    }
}
