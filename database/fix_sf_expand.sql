-- Quitar dateOfBirthNav del expand (no existe en este Sandbox)
UPDATE Config_EndpointParams 
SET ValorParametro = 'personNav/personalInfoNav,personNav/nationalIdNav,personNav/homeAddressNavDEFLT,jobInfoNav'
WHERE EndpointID = 2 AND NombreParametro = '$expand';

-- Desactivar el mapping de dateOfBirth ya que no viene en la respuesta sin el expand
UPDATE Config_FieldMappings SET EsActivo = 0
WHERE EndpointID = 2 AND JSON_Path = '$.personNav.dateOfBirth';

-- Verificar
SELECT NombreParametro, ValorParametro FROM Config_EndpointParams WHERE EndpointID = 2;
SELECT COUNT(*) AS MappingsActivos FROM Config_FieldMappings WHERE EndpointID = 2 AND EsActivo = 1;
