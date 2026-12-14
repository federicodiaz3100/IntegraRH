using System;
using System.Data;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

class Program
{
    static void Main()
    {
        string dbPath = @"C:\Proyectos\IntegraRH\deploy\integrarh.db";
        string connStr = $"Data Source={dbPath}";

        using (var conn = new SqliteConnection(connStr))
        {
            conn.Open();

            // 1. Schema de Log_ExecutionSteps
            Console.WriteLine("=== SCHEMA: Log_ExecutionSteps ===");
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(Log_ExecutionSteps);";
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        Console.WriteLine($"  Col: {reader[1]} | Type: {reader[2]}");
                    }
                }
            }

            // 2. Lotes 857, 858 en Log_ExecutionSteps
            Console.WriteLine("\n=== LOTES 857, 858 EN Log_ExecutionSteps ===");
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM Log_ExecutionSteps WHERE LoteID IN (857, 858);";
                long cnt = (long)cmd.ExecuteScalar();
                Console.WriteLine($"  Total registros: {cnt}");
            }

            // 3. Estados en Log_ExecutionSteps
            Console.WriteLine("\n=== ESTADOS EN Log_ExecutionSteps PARA LOTES 857, 858 ===");
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT DISTINCT LoteID 
                    FROM Log_ExecutionSteps 
                    WHERE LoteID IN (857, 858)
                    LIMIT 5;";
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        Console.WriteLine($"  LoteID: {reader[0]}");
                    }
                }
            }

            // 4. Muestra todas las columnas de un registro
            Console.WriteLine("\n=== SAMPLE RECORD FROM Log_ExecutionSteps (Lote 857) ===");
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM Log_ExecutionSteps WHERE LoteID = 857 LIMIT 1;";
                using (var reader = cmd.ExecuteReader())
                {
                    if (reader.Read())
                    {
                        for (int i = 0; i < reader.FieldCount; i++)
                        {
                            Console.WriteLine($"  {reader.GetName(i)}: {reader.GetValue(i)}");
                        }
                    }
                    else
                    {
                        Console.WriteLine("  No records found for LoteID 857");
                    }
                }
            }

            // 5. Schema de Log_BatchExecution
            Console.WriteLine("\n=== SCHEMA: Log_BatchExecution ===");
            try
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(Log_BatchExecution);";
                    using (var reader = cmd.ExecuteReader())
                    {
                        bool hasRows = false;
                        while (reader.Read())
                        {
                            hasRows = true;
                            Console.WriteLine($"  Col: {reader[1]} | Type: {reader[2]}");
                        }
                        if (!hasRows)
                            Console.WriteLine("  (No table or empty schema)");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Error: {ex.Message}");
            }

            // 6. Lotes 857, 858 en Log_ErrorDiagnostico
            Console.WriteLine("\n=== LOTES 857, 858 EN Log_ErrorDiagnostico ===");
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM Log_ErrorDiagnostico WHERE LoteID IN (857, 858);";
                long cnt = (long)cmd.ExecuteScalar();
                Console.WriteLine($"  Total registros: {cnt}");
            }

            conn.Close();
        }
    }
}
