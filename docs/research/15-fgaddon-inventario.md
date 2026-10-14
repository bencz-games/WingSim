# 15 — Inventário do FGAddon (2026-10-14)

O repositório oficial de aeronaves do FlightGear tem 676 aeronaves. `tools/fgaddon/inventory.py` lê de cada uma só o
`*-set.xml`: as notas que o próprio FlightGear registra (0–5 para modelo de voo, sistemas, cockpit e modelo 3D), o tipo
de modelo de voo, o estado e os autores. A tabela completa fica em [data/fgaddon-inventory.csv](data/fgaddon-inventory.csv).

**Como ler:**
- As notas são autoavaliação dos autores e não substituem a nossa validação.
- **JSBSim:** os sistemas são importáveis pela A2.
- **YASim:** aproveitamos o modelo 3D, as animações, o cockpit e os sons; o modelo de voo é sempre o nosso.
- **Não sobrescrever:** `A320-family`, `MD-11` e `MD-80` locais são checkouts git do grupo IDG.
- **777:** o 777 local (777-VMD, do GitHub) tem notas 5/5/5/5; o `777` do FGAddon tem 4/4/4/4.

Modelos de voo: yasim 479, jsb 148, jsb,yasim 13, jsb,null 11, null,yasim 7, null 5.

## Melhores notas (soma ≥ 16 de 20)

| Aeronave | Soma | FDM | Sist. | Cockpit | Modelo | Tipo | Estado | Descrição |
|---|---|---|---|---|---|---|---|---|
| `A320-family` | 20 | 5 | 5 | 5 | 5 | jsb | Pre V1.0 | Airbus A320-214 (CFM56-5B4) |
| `F-15` | 20 | 5 | 5 | 5 | 5 | jsb,null | production | F-15C |
| `Hurricane` | 20 | 5 | 5 | 5 | 5 | yasim | production | Hawker Hurricane IIb (Rembrandt) |
| `MD-11` | 20 | 5 | 5 | 5 | 5 | jsb | Pre V1.0 | McDonnell Douglas KMD-11 (PW4462, Fictional) |
| `Spitfire` | 20 | 5 | 5 | 5 | 5 | yasim | production | Supermarine Seafire MkIIIc |
| `c182s` | 20 | 5 | 5 | 5 | 5 | jsb,null |  | Cessna 182S (1996; Copilot for dual-control) |
| `f-14b` | 20 | 5 | 5 | 5 | 5 | jsb,null | production | Grumman F-14A |
| `ogel` | 20 | 5 | 5 | 5 | 5 | jsb | early-production | ogeL experimental for JSBSim 2.x (fg after 0.9.9) |
| `sopwithCamel` | 20 | 5 | 5 | 5 | 5 | larcsim,yasim | advanced production | Sopwith Camel 1F.1 (YASim) |
| `tu154b` | 20 | 5 | 5 | 5 | 5 | jsb | advanced production | Tupolev Tu-154b airliner |
| `707` | 19 | 4 | 5 | 5 | 5 | jsb,null | 2.2.7 | Boeing 707 Passenger |
| `Citation` | 19 | 5 | 4 | 5 | 5 | yasim | production | Cessna 550 Citation II Sierra / 551 Citation II/SP Sierra [Y |
| `ercoupe` | 19 | 5 | 4 | 5 | 5 | jsb | production | Ercoupe |
| `Cap10B` | 18 | 4 | 5 | 5 | 4 | jsb,null | production | Cap10B Copilot (JSBSim) |
| `Cap10C` | 18 | 4 | 5 | 5 | 4 | jsb,null | production | Cap10C Copilot (JSBSim) |
| `Jaguar-GR1` | 18 | 5 | 4 | 4 | 5 | jsb | production | SEPECAT Jaguar GR1 |
| `MD-80` | 18 | 5 | 5 | 4 | 4 | jsb | Pre V1.0 | McDonnell Douglas MD-81 (JT8D-217) |
| `PA28` | 18 | 5 | 5 | 4 | 4 | jsb | Stable | Piper PA28-161 Warrior II (160hp) |
| `SpaceShuttle` | 18 | 4 | 5 | 5 | 4 | jsb | O | NASA Space Shuttle Atlantis on TAEM |
| `Supermarine-Swift` | 18 | 5 | 3 | 5 | 5 | jsb | V1.0 | Supermarine Swift FR.5 |
| `bluebird` | 18 | 4 | 4 | 5 | 5 | ufo | early-production | Bluebird Explorer Hovercraft |
| `fkdr1` | 18 | 5 | 3 | 5 | 5 | jsb,larcsim | production | Fokker Dr.1 (JSBSim) |
| `p51d` | 18 | 5 | 4 | 4 | 5 | jsb | production | North American Aviation P-51D-25-NA |
| `wrightFlyer1903` | 18 | 5 | 3 | 5 | 5 | jsb,larcsim | production | 1903 Wright Flyer I (JSBSim) |
| `A-10` | 17 | 4 | 5 | 4 | 4 | yasim | production | Fairchild A-10 |
| `DR400-dauphin` | 17 | 4 | 4 | 5 | 4 | jsb | production | Robin DR400-dauphin (JSBSim) |
| `ERCO-Ercoupe` | 17 | 3 | 4 | 5 | 5 | yasim | production | ERCO Ercoupe (Yasim) |
| `Icaro_MRX13` | 17 | 5 | 5 | 3 | 4 | jsb | early production | Icaro Laminar 13 MRX |
| `LS4` | 17 | 3 | 5 | 4 | 5 | jsb | early production | Rolladen Schneider LS4a |
| `LS8` | 17 | 3 | 5 | 4 | 5 | jsb | early production | DG/Rolladen-Schneider LS8e neo |
| `PC-9M` | 17 | 4 | 4 | 4 | 5 | jsb | production | Pilatus PC-21 |
| `SenecaII` | 17 | 5 | 5 | 4 | 3 | jsb | production | PA34-200T Seneca II (no 3d model, 2d panel only) |
| `TL96` | 17 | 4 | 5 | 4 | 4 | jsb |  | TL96 Star (Passenger/Instructor) |
| `bf109` | 17 | 4 | 4 | 5 | 4 | yasim | production | Messerschmitt BF-109 G14 |
| `ec130` | 17 | 4 | 4 | 4 | 5 | yasim | production | Eurocopter EC130 B4 |
| `extra500` | 17 | 4 | 5 | 4 | 4 | jsb | production | Extra 500 |
| `f16` | 17 | 5 | 4 | 4 | 4 | jsb | production | General Dynamics YF-16 |
| `paraglider` | 17 | 5 | 4 | 4 | 4 | jsb | release | paraglider |
| `777` | 16 | 4 | 4 | 4 | 4 | yasim | production | Boeing 777-200 |
| `787-8` | 16 | 4 | 4 | 4 | 4 | jsb |  | Boeing 787-8 |
| `ASK21` | 16 | 4 | 4 | 4 | 4 | jsb,null,yasim | production | Schleicher ASK 21 Glider JSB |
| `B-25` | 16 | 4 | 4 | 4 | 4 | null,yasim |  | North-American B-25 Mitchell (YASim) |
| `CRJ700-family` | 16 | 3 | 5 | 4 | 4 | null,yasim | production | Bombardier CRJ1000 EuroLite |
| `Cessna-208B` | 16 | 4 | 4 | 4 | 4 | jsb | Heavy Development | Cessna 208B Grand Caravan (G1000 panel) |
| `Cessna337` | 16 | 3 | 3 | 5 | 5 | jsb | early-production | Cessna 337G Skymaster |
| `Dragonfly` | 16 | 4 | 4 | 5 | 3 | jsb | early production | Moyes Dragonfly |
| `HU-16A-Albatross` | 16 | 5 | 4 | 4 | 3 | jsb | Heavy Development | Grumman HU-16A Albatross |
| `J3Cub` | 16 | 4 | 4 | 4 | 4 | jsb | advanced production | Piper J-3 Cub (J3C-65, FG1000 Glass Cockpit) (JSBSim) |
| `JA37` | 16 | 4 | 4 | 4 | 4 | jsb | Early production | Saab AJS-37 Viggen |
| `JT-5B` | 16 | 5 | 3 | 4 | 4 | yasim | Beta 0.90 | JT-5B Autogyro (YASim) |
| `MiG-15` | 16 | 4 | 4 | 4 | 4 | jsb | advanced production | MiG-15bis |
| `Taurus` | 16 | 4 | 4 | 4 | 4 | jsb | production | Pipistrel Taurus Electro G2.5 |
| `Vostok-1` | 16 | 3 | 3 | 5 | 5 | jsb | beta | Vostok-1 in orbit |
| `ZivkoEdge` | 16 | 5 | 2 | 5 | 4 | jsb | beta | Zivko EDGE 540 |
| `an24b` | 16 | 5 | 4 | 4 | 3 | jsb | production | Antonov An-24B |
| `c210-family` | 16 | 4 | 4 | 4 | 4 | jsb | alpha | Cessna P210N Pressurized Centurion (JSBsim) |
| `ch53e` | 16 | 4 | 2 | 5 | 5 | yasim | 1.5 | Sikorsky CH-53E Super Stallion (Yasim) |
| `dhc6` | 16 | 2 | 4 | 5 | 5 | jsb,yasim | advanced production | de Havilland Canada DHC-6-300 Twin Otter (PT6A-27), Wheels |

## Asas rotativas (frente R1)

| Aeronave | Soma | FDM | Sist. | Cockpit | Modelo | Tipo | Descrição |
|---|---|---|---|---|---|---|---|
| `ec130` | 17 | 4 | 4 | 4 | 5 | yasim | Eurocopter EC130 B4 |
| `JT-5B` | 16 | 5 | 3 | 4 | 4 | yasim | JT-5B Autogyro (YASim) |
| `ch53e` | 16 | 4 | 2 | 5 | 5 | yasim | Sikorsky CH-53E Super Stallion (Yasim) |
| `Sikorsky-Erickson-S64` | 15 | 4 | 3 | 4 | 4 | yasim | Sikorsky Erickson S-64E 9000x2 AirCrane (Yasim) |
| `ec135` | 15 | 4 | 1 | 5 | 5 | yasim | Eurocopter EC135 P2 |
| `R44` | 14 | 3 | 3 | 4 | 4 | yasim | Robinson R44 Clipper (YASim) |
| `rah-66` | 14 | 4 | 2 | 3 | 5 | yasim | Boeing-Sikorsky RAH-66 Comanche |
| `Mil-Mi-24` | 13 | 4 | 2 | 3 | 4 | yasim | Mil Mi 24V Hind-E (Yasim) |
| `R22` | 13 | 3 | 2 | 4 | 4 | yasim | Robinson R22 Beta II |
| `Alouette-III` | 12 | 3 | 3 | 3 | 3 | jsb | Alouette-III |
| `OH-58D` | 12 | 3 | 2 | 3 | 4 | yasim | Bell OH-58D Kiowa Warrior |
| `Sikorsky-S58` | 12 | 3 | 2 | 3 | 4 | yasim | Sikorsky S58 (Yasim) |
| `Alouette-II` | 11 | 3 | 2 | 2 | 4 | yasim | Alouette II (Yasim) |
| `Sikorsky-CH-37B-Mojave` | 11 | 4 | 1 | 2 | 4 | yasim | Sikorsky CH-37 Mojave (Yasim) |
| `Tigre` | 11 | 3 | 2 | 3 | 3 | yasim | Eurocopter EC 665 (Yasim) |
| `UH-1` | 11 | 3 | 2 | 2 | 4 | yasim | Bell 212 "TwinHuey" |
| `UH-60` | 11 | 3 | 2 | 2 | 4 | yasim | Sikorsky UH60 BlackHawk |
| `bo105` | 11 | 5 | 1 | 2 | 3 | yasim | Eurocopter Bo105 CBS |
| `Ka-50` | 10 | 3 | 1 | 2 | 4 | yasim | Kamov Ka 50 Black Shark (Yasim) |
| `Sikorsky-S92` | 10 | 3 | 1 | 2 | 4 | yasim | Sikorsky S92 |
| `V22-Osprey` | 10 | 3 | 2 | 2 | 3 | yasim | Bell Boeing V22 Osprey (Yasim) |
| `Mil-Mi-2` | 9 | 2 | 1 | 2 | 4 | yasim | Mil Mi 2 "Hoplite" (Yasim) |
| `Mil-Mi-12` | 8 | 2 | 1 | 1 | 4 | yasim | Mil Mi 12 (Yasim) |
| `H-21C-Shawnee` | — | — | — | — | — | yasim | Piasecki_H-21C_Helicopter |
| `HUP-Retriever` | — | — | — | — | — | yasim | Piasecki_HUP_Helicopter |
| `Lynx-WG13` | — | — | — | — | — | yasim | Lynx-WG13_Helicopter |
| `S-51-Dragonfly` | — | — | — | — | — | yasim | Sikorsky-S51_Helicopter |
| `Sikorsky-76C` | — | — | — | — | — | yasim | Sikorsky S76C++ |
| `VMX22-Osprey` | — | — | — | — | — | yasim | Bell Boeing VMX22 Osprey (Yasim) |
| `apache` | — | — | — | — | — | yasim | Apache AH64 D Longbow |
| `ch47` | — | — | — | — | — | yasim | CH-47 Chinook |
