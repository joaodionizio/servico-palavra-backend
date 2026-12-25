# Evidências numéricas locais da Entrega 3.7

Tempos em ms. Cada célula contém p50 / p95 / máximo. O p95 usa o posto mais próximo. Com três rodadas, p95 coincide com o máximo. Os cenários de leitura têm 12 amostras.

## Inicialização e primeira utilização

| Versão | Cenário | Métrica | p50 / p95 / máximo | n |
|---|---|---|---:|---:|
| baseline | first_seed | ready_ms | 1173.9 / 1173.9 / 1173.9 | 1 |
| baseline | cold_api | ready_ms | 889.3 / 894.2 / 894.2 | 3 |
| baseline | cold_api | login_ms | 113.7 / 116.0 / 116.0 | 3 |
| baseline | cold_api | dashboard_ms | 62.7 / 63.2 / 63.2 | 3 |
| baseline | cold_api | warm_dashboard_ms | 6.3 / 6.3 / 6.3 | 3 |
| baseline | cold_api | login + dashboard | 176.4 / 179.3 / 179.3 | 3 |
| baseline | cold_api | health + login + dashboard | 1068.0 / 1070.5 / 1070.5 | 3 |
| baseline | limited | ready_ms | 27656.0 / 28631.5 / 28631.5 | 3 |
| baseline | limited | login_ms | 5298.9 / 5503.4 / 5503.4 | 3 |
| baseline | limited | dashboard_ms | 3104.3 / 3501.0 / 3501.0 | 3 |
| baseline | limited | warm_dashboard_ms | 403.3 / 494.1 / 494.1 | 3 |
| baseline | limited | login + dashboard | 8006.2 / 8800.0 / 8800.0 | 3 |
| baseline | limited | health + login + dashboard | 36456.0 / 36537.6 / 36537.6 | 3 |
| baseline | cold_api_delayed | ready_ms | 2104.4 / 2131.3 / 2131.3 | 3 |
| baseline | cold_both | api_ready_ms | 912.8 / 912.8 / 912.8 | 1 |
| baseline | cold_both | postgres_restart_ms | 318.6 / 318.6 / 318.6 | 1 |
| baseline | db_recovery | unavailable_ms | 48.7 / 48.7 / 48.7 | 1 |
| baseline | db_recovery | recovered_request_ms | 37.0 / 37.0 / 37.0 | 1 |
| candidate | first_seed | ready_ms | 1288.0 / 1288.0 / 1288.0 | 1 |
| candidate | cold_api | ready_ms | 1028.0 / 1037.2 / 1037.2 | 3 |
| candidate | cold_api | login_ms | 121.2 / 122.5 / 122.5 | 3 |
| candidate | cold_api | dashboard_ms | 64.1 / 64.3 / 64.3 | 3 |
| candidate | cold_api | warm_dashboard_ms | 6.6 / 7.8 / 7.8 | 3 |
| candidate | cold_api | login + dashboard | 185.5 / 186.6 / 186.6 | 3 |
| candidate | cold_api | health + login + dashboard | 1214.6 / 1217.8 / 1217.8 | 3 |
| candidate | limited | ready_ms | 28630.5 / 28883.1 / 28883.1 | 3 |
| candidate | limited | login_ms | 6103.7 / 7395.9 / 7395.9 | 3 |
| candidate | limited | dashboard_ms | 2991.0 / 3290.5 / 3290.5 | 3 |
| candidate | limited | warm_dashboard_ms | 409.6 / 599.6 / 599.6 | 3 |
| candidate | limited | login + dashboard | 9094.7 / 10002.2 / 10002.2 | 3 |
| candidate | limited | health + login + dashboard | 37725.3 / 37974.0 / 37974.0 | 3 |
| candidate | cold_api_delayed | ready_ms | 2204.5 / 2216.3 / 2216.3 | 3 |
| candidate | cold_both | api_ready_ms | 1015.6 / 1015.6 / 1015.6 | 1 |
| candidate | cold_both | postgres_restart_ms | 248.9 / 248.9 / 248.9 | 1 |
| candidate | db_recovery | unavailable_ms | 48.1 / 48.1 / 48.1 | 1 |
| candidate | db_recovery | recovered_request_ms | 42.9 / 42.9 / 42.9 | 1 |
| seed-experiment | first_seed | ready_ms | 1181.7 / 1181.7 / 1181.7 | 1 |
| seed-experiment | cold_api | ready_ms | 900.8 / 1058.0 / 1058.0 | 3 |
| seed-experiment | cold_api | login_ms | 118.9 / 123.1 / 123.1 | 3 |
| seed-experiment | cold_api | dashboard_ms | 61.5 / 74.9 / 74.9 | 3 |
| seed-experiment | cold_api | warm_dashboard_ms | 6.4 / 6.5 / 6.5 | 3 |
| seed-experiment | cold_api | login + dashboard | 180.4 / 198.0 / 198.0 | 3 |
| seed-experiment | cold_api | health + login + dashboard | 1097.3 / 1238.4 / 1238.4 | 3 |
| seed-experiment | limited | ready_ms | 26947.8 / 29124.6 / 29124.6 | 3 |
| seed-experiment | limited | login_ms | 5298.2 / 6600.5 / 6600.5 | 3 |
| seed-experiment | limited | dashboard_ms | 3200.7 / 3505.0 / 3505.0 | 3 |
| seed-experiment | limited | warm_dashboard_ms | 205.6 / 303.6 / 303.6 | 3 |
| seed-experiment | limited | login + dashboard | 8398.4 / 10105.5 / 10105.5 | 3 |
| seed-experiment | limited | health + login + dashboard | 35147.3 / 39230.1 / 39230.1 | 3 |
| seed-experiment | cold_api_delayed | ready_ms | 1984.4 / 1989.9 / 1989.9 | 3 |
| seed-experiment | cold_both | api_ready_ms | 882.5 / 882.5 / 882.5 | 1 |
| seed-experiment | cold_both | postgres_restart_ms | 270.7 / 270.7 / 270.7 | 1 |
| seed-experiment | db_recovery | unavailable_ms | 70.4 / 70.4 / 70.4 | 1 |
| seed-experiment | db_recovery | recovered_request_ms | 31.7 / 31.7 / 31.7 | 1 |

## Fases de inicialização

As fases de conexão são subconjunto da operação de schema/seed e os tempos acumulados se sobrepõem. O runtime anterior a Main e o agendamento do contêiner não são medidos isoladamente.

| Versão | Cenário | Fase | p50 / p95 / máximo | n |
|---|---|---|---:|---:|
| baseline | cold_api | database_schema | 437.6 / 439.2 / 439.2 | 3 |
| baseline | cold_api | seed | 121.9 / 124.1 / 124.1 | 3 |
| baseline | cold_api | data_protection_store | 17.0 / 17.5 / 17.5 | 3 |
| baseline | cold_api | main_to_app_built_ms | 659.2 / 665.5 / 665.5 | 3 |
| baseline | limited | database_schema | 15996.8 / 16812.3 / 16812.3 | 3 |
| baseline | limited | seed | 4104.5 / 4798.2 / 4798.2 | 3 |
| baseline | limited | data_protection_store | 803.1 / 1005.9 / 1005.9 | 3 |
| baseline | limited | main_to_app_built_ms | 22687.6 / 23795.3 / 23795.3 | 3 |
| baseline | cold_api_delayed | database_schema | 926.1 / 928.0 / 928.0 | 3 |
| baseline | cold_api_delayed | seed | 377.2 / 378.5 / 378.5 | 3 |
| baseline | cold_api_delayed | data_protection_store | 334.0 / 337.3 / 337.3 | 3 |
| baseline | cold_api_delayed | main_to_app_built_ms | 1402.6 / 1411.3 / 1411.3 | 3 |
| candidate | cold_api | configuration | 33.8 / 34.9 / 34.9 | 3 |
| candidate | cold_api | service_registration | 17.6 / 17.7 / 17.7 | 3 |
| candidate | cold_api | host_build | 14.6 / 14.7 / 14.7 | 3 |
| candidate | cold_api | context_and_model | 287.1 / 289.3 / 289.3 | 3 |
| candidate | cold_api | database_connection | 37.2 / 37.6 / 37.6 | 3 |
| candidate | cold_api | database_schema | 157.6 / 158.7 / 158.7 | 3 |
| candidate | cold_api | seed | 128.6 / 129.5 / 129.5 | 3 |
| candidate | cold_api | data_protection_store | 17.2 / 17.3 / 17.3 | 3 |
| candidate | cold_api | main_to_app_built_ms | 672.7 / 673.0 / 673.0 | 3 |
| candidate | cold_api | main_to_host_started | 728.0 / 728.2 / 728.2 | 3 |
| candidate | limited | configuration | 697.5 / 701.3 / 701.3 | 3 |
| candidate | limited | service_registration | 405.9 / 499.5 / 499.5 | 3 |
| candidate | limited | host_build | 499.7 / 505.9 / 505.9 | 3 |
| candidate | limited | context_and_model | 10216.0 / 10792.3 / 10792.3 | 3 |
| candidate | limited | database_connection | 1396.5 / 1501.5 / 1501.5 | 3 |
| candidate | limited | database_schema | 5792.0 / 5801.5 / 5801.5 | 3 |
| candidate | limited | seed | 5400.2 / 5406.9 / 5406.9 | 3 |
| candidate | limited | data_protection_store | 703.6 / 799.7 / 799.7 | 3 |
| candidate | limited | main_to_app_built_ms | 24000.3 / 24103.8 / 24103.8 | 3 |
| candidate | limited | main_to_host_started | 26598.2 / 27192.1 / 27192.1 | 3 |
| candidate | cold_api_delayed | configuration | 35.9 / 37.8 / 37.8 | 3 |
| candidate | cold_api_delayed | service_registration | 16.6 / 17.9 / 17.9 | 3 |
| candidate | cold_api_delayed | host_build | 14.6 / 15.0 / 15.0 | 3 |
| candidate | cold_api_delayed | context_and_model | 295.1 / 336.1 / 336.1 | 3 |
| candidate | cold_api_delayed | database_connection | 206.1 / 210.1 / 210.1 | 3 |
| candidate | cold_api_delayed | database_schema | 654.4 / 673.4 / 673.4 | 3 |
| candidate | cold_api_delayed | seed | 387.9 / 421.2 / 421.2 | 3 |
| candidate | cold_api_delayed | data_protection_store | 339.7 / 356.0 / 356.0 | 3 |
| candidate | cold_api_delayed | main_to_app_built_ms | 1478.6 / 1482.3 / 1482.3 | 3 |
| candidate | cold_api_delayed | main_to_host_started | 1929.8 / 1952.4 / 1952.4 | 3 |
| seed-experiment | cold_api | configuration | 31.2 / 33.6 / 33.6 | 3 |
| seed-experiment | cold_api | service_registration | 17.3 / 17.5 / 17.5 | 3 |
| seed-experiment | cold_api | host_build | 14.9 / 14.9 / 14.9 | 3 |
| seed-experiment | cold_api | context_and_model | 280.7 / 289.3 / 289.3 | 3 |
| seed-experiment | cold_api | database_connection | 38.0 / 39.5 / 39.5 | 3 |
| seed-experiment | cold_api | database_schema | 157.8 / 158.1 / 158.1 | 3 |
| seed-experiment | cold_api | seed | 147.4 / 156.4 / 156.4 | 3 |
| seed-experiment | cold_api | data_protection_store | 17.2 / 17.4 / 17.4 | 3 |
| seed-experiment | cold_api | main_to_app_built_ms | 679.9 / 699.4 / 699.4 | 3 |
| seed-experiment | cold_api | main_to_host_started | 734.2 / 754.1 / 754.1 | 3 |
| seed-experiment | limited | configuration | 600.8 / 610.0 / 610.0 | 3 |
| seed-experiment | limited | service_registration | 400.8 / 588.8 / 588.8 | 3 |
| seed-experiment | limited | host_build | 498.8 / 602.6 / 602.6 | 3 |
| seed-experiment | limited | context_and_model | 9089.3 / 9999.2 / 9999.2 | 3 |
| seed-experiment | limited | database_connection | 1300.4 / 1503.8 / 1503.8 | 3 |
| seed-experiment | limited | database_schema | 5904.8 / 6106.3 / 6106.3 | 3 |
| seed-experiment | limited | seed | 5102.9 / 5697.0 / 5697.0 | 3 |
| seed-experiment | limited | data_protection_store | 502.6 / 892.2 / 892.2 | 3 |
| seed-experiment | limited | main_to_app_built_ms | 22404.7 / 24694.4 / 24694.4 | 3 |
| seed-experiment | limited | main_to_host_started | 24904.4 / 26697.4 / 26697.4 | 3 |
| seed-experiment | cold_api_delayed | configuration | 32.8 / 32.9 / 32.9 | 3 |
| seed-experiment | cold_api_delayed | service_registration | 16.2 / 16.6 / 16.6 | 3 |
| seed-experiment | cold_api_delayed | host_build | 15.3 / 18.9 / 18.9 | 3 |
| seed-experiment | cold_api_delayed | context_and_model | 283.9 / 291.0 / 291.0 | 3 |
| seed-experiment | cold_api_delayed | database_connection | 198.4 / 215.9 / 215.9 | 3 |
| seed-experiment | cold_api_delayed | database_schema | 642.5 / 643.4 / 643.4 | 3 |
| seed-experiment | cold_api_delayed | seed | 280.7 / 283.1 / 283.1 | 3 |
| seed-experiment | cold_api_delayed | data_protection_store | 365.1 / 367.1 / 367.1 | 3 |
| seed-experiment | cold_api_delayed | main_to_app_built_ms | 1308.3 / 1308.5 / 1308.5 | 3 |
| seed-experiment | cold_api_delayed | main_to_host_started | 1755.4 / 1781.0 / 1781.0 | 3 |

## Leituras do Plano Bíblico

| Versão | Atraso por sentido | Concorrência | Rota | p50 / p95 / máximo | SQL total em 12 leituras | Bytes HTTP por leitura |
|---|---:|---:|---|---:|---:|---:|
| baseline | 0 | 1 | legacy | 4.3 / 25.2 / 25.2 | 96 | 66701 |
| baseline | 0 | 1 | summary | 3.7 / 23.0 / 23.0 | 132 | 1884 |
| baseline | 0 | 4 | legacy | 13.6 / 21.8 / 21.8 | 93 | 66701 |
| baseline | 0 | 4 | summary | 6.4 / 8.5 / 8.5 | 132 | 1884 |
| baseline | 15 | 1 | legacy | 234.1 / 266.8 / 266.8 | 96 | 66701 |
| baseline | 15 | 1 | summary | 331.8 / 373.5 / 373.5 | 132 | 1884 |
| baseline | 15 | 4 | legacy | 220.0 / 325.6 / 325.6 | 93 | 66701 |
| baseline | 15 | 4 | summary | 314.5 / 332.1 / 332.1 | 132 | 1884 |
| candidate | 0 | 1 | legacy | 4.6 / 25.4 / 25.4 | 96 | 66701 |
| candidate | 0 | 1 | summary | 3.4 / 22.8 / 22.8 | 108 | 1884 |
| candidate | 0 | 4 | legacy | 11.7 / 23.0 / 23.0 | 93 | 66701 |
| candidate | 0 | 4 | summary | 6.3 / 7.9 / 7.9 | 108 | 1884 |
| candidate | 15 | 1 | legacy | 250.8 / 312.3 / 312.3 | 96 | 66701 |
| candidate | 15 | 1 | summary | 288.5 / 311.0 / 311.0 | 108 | 1884 |
| candidate | 15 | 4 | legacy | 250.2 / 378.6 / 378.6 | 93 | 66701 |
| candidate | 15 | 4 | summary | 272.2 / 286.0 / 286.0 | 108 | 1884 |
| seed-experiment | 0 | 1 | legacy | 4.5 / 25.2 / 25.2 | 96 | 66701 |
| seed-experiment | 0 | 1 | summary | 4.8 / 26.3 / 26.3 | 108 | 1884 |
| seed-experiment | 0 | 4 | legacy | 8.0 / 12.8 / 12.8 | 93 | 66701 |
| seed-experiment | 0 | 4 | summary | 5.8 / 6.8 / 6.8 | 108 | 1884 |
| seed-experiment | 15 | 1 | legacy | 233.5 / 274.7 / 274.7 | 96 | 66701 |
| seed-experiment | 15 | 1 | summary | 263.3 / 298.2 / 298.2 | 108 | 1884 |
| seed-experiment | 15 | 4 | legacy | 210.1 / 331.2 / 331.2 | 93 | 66701 |
| seed-experiment | 15 | 4 | summary | 243.5 / 260.0 / 260.0 | 108 | 1884 |

## Recursos do contêiner da API

| Versão | Cenário | CPU acumulada em s, p50 / p95 / máximo | Pico de memória em MiB, p50 / p95 / máximo |
|---|---|---:|---:|
| baseline | cold_api | 1.0 / 1.0 / 1.0 | 168.0 / 168.2 / 168.2 |
| baseline | limited | 3.7 / 3.7 / 3.7 | 159.1 / 164.6 / 164.6 |
| candidate | cold_api | 1.1 / 1.1 / 1.1 | 164.7 / 169.0 / 169.0 |
| candidate | limited | 3.9 / 4.0 / 4.0 | 163.2 / 166.9 / 166.9 |
| seed-experiment | cold_api | 1.1 / 1.1 / 1.1 | 167.9 / 168.0 / 168.0 |
| seed-experiment | limited | 3.6 / 4.0 / 4.0 | 163.6 / 165.3 / 165.3 |

Os arquivos JSON preservam as amostras. CPU acumulada e pico incluem a utilização da API até a coleta, incluindo login e duas leituras do dashboard. Os bytes são corpos HTTP sem compressão no ensaio. A contagem SQL é de pg_stat_statements e inclui autenticação e comandos auxiliares. O cenário legacy agrega as duas rotas anteriores. O proxy adiciona 15 ms por bloco TCP e sentido, uma aproximação de laboratório, sem reproduzir a rede de um provedor.
